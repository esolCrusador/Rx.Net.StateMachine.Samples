# 08 — TestingWorkflows (the Fast/Slow test pattern)

This sample's workflow is intentionally tiny (ask a question → wait for an
answer, racing a timeout). **The subject is the test project**: the
Fast/Slow tiering every other sample copies, distilled into three pieces —
a context builder, a per-test harness, and an abstract test class with
nested tier subclasses.

## Run the demo

```bash
docker compose up -d postgres        # from the repo root, host port 15432
dotnet run --project samples/08-TestingWorkflows/TestingWorkflows            # answers "Blue"
dotnet run --project samples/08-TestingWorkflows/TestingWorkflows -- --timeout
```

## Run the tests

```bash
# Fast tier: EF InMemory, no Docker, ~1s — logic, replay, filtering, timeouts
dotnet test samples/08-TestingWorkflows/TestingWorkflows.Tests --filter Category=Fast

# Slow tier: the SAME facts against real PostgreSQL (Testcontainers)
dotnet test samples/08-TestingWorkflows/TestingWorkflows.Tests --filter Category=Slow
```

Both tiers pass 3/3 here, and the facts are literally the same methods.

## The pattern (copy this)

### 1. `SurveyTestContextBuilder` — the only tier-aware code

Adapted from the lib's own `StateMachineTestContextBuilder.Fast()`/`Slow()`,
with PostgreSQL/Testcontainers in place of the lib tests' local SQL Server:

```csharp
public static DbContextOptions<SurveyDbContext> Fast()
    => new DbContextOptionsBuilder<SurveyDbContext>()
        .UseInMemoryDatabase($"survey-fast-{Guid.NewGuid():N}").Options;   // unique per test

public static DbContextOptions<SurveyDbContext> Slow(string connectionString)
    => new DbContextOptionsBuilder<SurveyDbContext>()
        .UseNpgsql(connectionString).Options;
```

Unique InMemory database name per test = isolation without cleanup code.

### 2. `WorkflowTestHarness` — doubles + seeding, once

Builds the DI container with a **manual scheduler** (virtual time) and a
**recording chat**, creates the schema, seeds the context row (sessions FK
to it — see sample 02's README), and exposes the same runner entry points a
real host uses. Facts drive the workflow through those — the state machine
itself is never mocked, because it *is* the thing under test.

### 3. Abstract facts + nested tiers

```csharp
public abstract class SurveyTests : IAsyncLifetime
{
    protected abstract Task<DbContextOptions<SurveyDbContext>> CreateOptionsAsync();
    // …all [Fact]s here, tier-agnostic…

    [Trait("Category", "Fast")]
    public sealed class Fast : SurveyTests
    {
        protected override Task<DbContextOptions<SurveyDbContext>> CreateOptionsAsync()
            => Task.FromResult(SurveyTestContextBuilder.Fast());
    }

    [Trait("Category", "Slow")]
    public sealed class Slow : SurveyTests
    {
        private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17")…
        protected override async Task<DbContextOptions<SurveyDbContext>> CreateOptionsAsync()
        {
            await _container.StartAsync();
            return SurveyTestContextBuilder.Slow(_container.GetConnectionString());
        }
        public override async Task DisposeAsync() { … }
    }
}
```

Rules that make it work:

- Facts live **only** in the abstract base; nested classes add no tests.
- Setup that differs per tier is exactly one method: `CreateOptionsAsync()`.
- `ManualScheduleService` (virtual time) in both tiers — timeout facts
  advance the clock instead of sleeping; deterministic and fast.
- Harness/disposal are `virtual` in the base so `Slow` can also dispose its
  container (the classic `CS0506` trap if you forget).
- `[Trait("Category", "Fast"/"Slow")]` on the nested classes drives the
  filters above and the repo CI (`.github/workflows/build.yml` runs both).

Per-test-class container (this pattern) vs a shared collection fixture:
per-class is simpler — `postgres:17` pulls once and starts in ~2s; container
startup is the Slow tier's accepted cost. Reach for a shared fixture only
when a suite grows large enough to care.

## What each tier catches (and misses)

| | Fast (EF InMemory) | Slow (PostgreSQL) |
|---|---|---|
| Flow logic, replay, branch/filter semantics | ✅ | ✅ |
| Timeout races (virtual time) | ✅ | ✅ |
| `xmin` optimistic concurrency + retry | simulated token only | ✅ real |
| Postgres quoting/SQL generation (`"Name"`, xmin DDL) | ❌ (no SQL) | ✅ |
| FK violations (unseeded context row) | partially | ✅ |
| JSON step/item round-trips | ✅ | ✅ |

Rule of thumb: **develop against Fast, gate merges on both.** A fact that
only makes sense against a real database (concurrency hammer — sample 02)
lives in `Slow` only; everything else runs twice for free.

## Copy checklist for a new sample's tests

1. App exposes bootstrapper accepting `Func<IServiceProvider, DbContextOptions<TCtx>>`
   + optional scheduler/chat doubles (every sample here does).
2. Tests project: xUnit + Shouldly + `Microsoft.EntityFrameworkCore.InMemory`
   + `Testcontainers.PostgreSql`.
3. `XTestContextBuilder` with `Fast()` (unique name) / `Slow(connectionString)`.
4. Harness: manual scheduler + recording doubles, `EnsureCreatedAsync` +
   seed context row, dispose provider (`virtual DisposeAsync` in base!).
5. Abstract test class with facts; nested `Fast`/`Slow` with traits.
6. Watch the traps: seed before start (FK), register `JsonSerializerOptions`
   (bootstrapper does), give the demo its own database name
   (`EnsureCreated` no-ops once any tables exist), advance virtual time —
   never `Thread.Sleep` a timeout fact.

## Files

| File | Role |
|---|---|
| `SurveyWorkflow.cs` … `SurveyRunner.cs` | The tiny workflow under test |
| `SurveyTestContextBuilder.cs` | Tier-aware options factory (the pattern's core) |
| `WorkflowTestHarness.cs` | Doubles, seeding, runner shortcuts |
| `SurveyTests.cs` | Abstract facts + nested Fast/Slow tiers |

## AI adaptation guide

- New workflow? Add facts to the abstract class; they instantly run in both tiers.
- Fact needs a real database quirk (concurrency, raw SQL)? Put it in `Slow` only, and say why in its name/comment.
- API sample (06)? Same pattern via `WebApplicationFactory`: Fast swaps
  `DbContextOptions` for InMemory in `ConfigureServices`, Slow points
  `ConnectionStrings:*` at a container — app code resolves options from DI.
- Message-broker sample (09)? Slow swaps in `Testcontainers.RabbitMq` the same way.

## Try breaking it

- Change `Fast()` to a fixed InMemory name: tests start leaking sessions
  into each other (duplicate-step/FK noise) — isolation was load-bearing.
- Make the timeout fact `await Task.Delay(31_000)` instead of advancing the
  manual scheduler: it still passes, ~30s slower, and flakes under load.
  Virtual time exists precisely to avoid this.
- Delete the participant seeding in the harness: Fast may still pass
  (InMemory is laxer), Slow fails with an FK violation — a tier-divergence
  caught only because both tiers run the same facts.
