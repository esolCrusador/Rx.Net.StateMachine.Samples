# AGENTS.md — working in Rx.Net.StateMachine.Samples

You are in the samples repo for [Rx.Net.StateMachine](https://github.com/esolCrusador/Rx.Net.StateMachine).
The library source is the git submodule at `externals/Rx.Net.StateMachine` (build phase A —
see README "NuGet flip" for why, and how it switches to PackageReference later).

## Which sample teaches what

| Need | Sample |
|---|---|
| Minimal workflow, non-persistent, no DB | `samples/01-HelloWorkflow` |
| Full saga: awaiting external events, timeout branch, compensation, cancellation, concurrency | `samples/02-FintechOrderSaga` |
| Awaiter registration & event routing basics | `samples/03-UserRegistrationDialog` |
| `WhenAll` parallel branches, `Loop`, nested workflows | `samples/04-ParallelAndLoops` |
| Telegram bot (polling only, simulate mode) | `samples/05-TelegramBot` |
| ASP.NET Core API hosting + restart-resume | `samples/06-PersistedApi` |
| Visual graph editor (**Foblex Flow** — the recommended Angular workflow editor: https://github.com/Foblex/f-flow) + backend graph interpreter | `samples/07-FoblexFlowEditor` |
| How to test workflows (Fast/Slow pattern) | `samples/08-TestingWorkflows` |
| RabbitMQ adapter (`RabbitMQ.Client`), W3C traceparent headers | `samples/09-RabbitMqIntegration` |
| Durable scheduling with Quartz.NET (AdoJobStore on Postgres) | `samples/11-QuartzScheduling` |

## Rules

- **Never invent awaiter/context-filter wiring.** Copy the registration shape from the
  sample that teaches it (usually 02 or 03) and adapt names/ids only.
- Every sample is self-contained: no shared sample library. Copying a small helper
  (DbContext, bootstrapper chain, test fixture) per sample is intentional.
- Database samples run on **PostgreSQL + Npgsql only** (see root `docker-compose.yaml`).
  EF InMemory is allowed **only** in Fast-tier tests, never in sample app code.
- Test standard: xUnit + Shouldly, same test classes inherited by nested `Fast()`
  (EF InMemory, logic only) and `Slow()` (Testcontainers.PostgreSql; `WebApplicationFactory`
  + HttpClient for API sample; Testcontainers.RabbitMq for 09) subclasses,
  `[Trait("Category", "Fast")]` / `"Slow"`. Pattern source: sample 08.
- The state-machine lib is transport- and scheduler-agnostic: events enter via
  `WorkflowManager.HandleEvent`, time-based events are just events produced by a
  scheduler (fake in tests, in-app timer in 02, Quartz in 11). Keep adapters thin.
- Tracing (`Activity`/OpenTelemetry propagation) is **deferred to a later phase** —
  do not add it ad hoc; see lib repo issues.
- Telegram: polling only (`Telegram.Bot` `StartReceiving`). Never add webhook code,
  public endpoints, or tunnels.

## Hard-won lessons (samples 01–04, verified the painful way)

- **Bootstrapper must register `JsonSerializerOptions`**
  (`services.TryAddSingleton(new JsonSerializerOptions())`) — the EF unit-of-work
  factory needs it from DI; forgetting it fails at first `Start`.
- **Seed the context row before starting.** `SessionStates` FKs to the context
  table (`ShopperContext`, `ChatUserContext`, …). Demos/tests call an
  `EnsureXxxAsync` helper after `EnsureCreatedAsync`.
- **One database per sample** (`rxsm_orders`, `rxsm_registration`, `rxsm_reports`, …).
  `Database.EnsureCreated()` is a no-op once *any* tables exist in the DB.
- **Local Postgres port is 15432** on the dev machine (a native Windows PostgreSQL
  service owns 5432); compose maps `15432:5432`. Default connection strings use 15432.
- **Never recreate patterns from memory for awaiter wiring** — but do reuse these
  shapes: awaiter id = routing key (`message-{chatId}`), dispatcher adapter
  (`IScheduler.Handler` → `HandleEvent`), manual scheduler in tests.
- **`WhenAll` branches must persist their own result** (`.Persist($"Ready#{index}")`
  inside the branch scope, id distinct from the `StopAndWait` state id). Without it,
  branch #1's completion is forgotten on the replay triggered by branch #2's event.
- **Replayed side effects need send-once guards**: on resume, operators between
  persisted steps re-execute. Guard sends/schedules/publishes with
  `scope.TryGetStep(checkpoint)` and persist the checkpoint right after the effect.
- **Demo runs pollute shared DBs**: leftover parked sessions receive later runs'
  events (awaiter ids may be global, e.g. `source-ready-crm`). Use unique context
  keys per run (sample 04 draws a random report id) or fresh databases.
- **`FinallyAsync` runs on every park** with `isExecuted == false` — gate on the flag.
- **`RemoveScopeAwaitersAsync()` throws at root scope** (`StatePrefix is null`) —
  don't call it from a root-scope `Finally`.
- **`scope.Loop(prefix, iteration, exit)`**: exit predicate is
  `Func<TResult, bool>` *or* `Func<TResult, StateMachineScope, bool>`; iteration
  scopes are recursive (`{prefix}-{depth}`) — guards inside must use the same scope.
- **Scheduler adapters must be fire-and-forget**: awaiting the delay inside a
  workflow step blocks the handling that should park on the timer's event.
- **`WorkflowManager` signatures need explicit tokens**: `Start<T>(ctx, src).Workflow<T>(ct)`,
  `HandleEvent(ev, null, ct)`, `GetResult(id, ct)` (it polls internally — wrap in a
  timeout CTS). The lib's own tests sometimes call overloads that don't exist —
  trust the current API, not old test code.
