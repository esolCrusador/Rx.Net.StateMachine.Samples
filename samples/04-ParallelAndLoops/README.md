# 04 — ParallelAndLoops (WhenAll, Loop, nested controls)

A report pipeline that shows the three composition primitives you combine to
build bigger workflows:

1. **`WhenAll`** — wait for N independent branches (data sources), in any order.
2. **A nested control** — a reusable sub-flow (`ApprovalControl`) composed in a
   child scope via `BeginScope`, the same role `RequestCommentControl` plays
   in Wisk and in the lib's own tests.
3. **`Loop`** — retry an operation with a scheduled delay until it succeeds
   or attempts are exhausted. Each iteration runs in a recursive scope.

Plus `TapException`/`FinallyAsync` for error visibility and completion logging.

## Diagram

```mermaid
stateDiagram-v2
    [*] --> Collecting: WhenAll over sources\n(per-branch scope + Persist Ready#{index})
    Collecting --> Approval: all SourceReady received\n(Persist SourcesReady)
    Approval --> Publishing: ApprovalDecided(approved)\n(nested control, approval scope)
    Approval --> [*]: rejected (0 publishes)
    Publishing --> Publishing: attempt failed\n+ DelayElapsed (Loop iteration++)
    Publishing --> [*]: published / attempts exhausted
```

## Run

```bash
docker compose up -d postgres        # from the repo root, host port 15432
dotnet run --project samples/04-ParallelAndLoops/ParallelAndLoops                 # approve, publish on 3rd attempt
dotnet run --project samples/04-ParallelAndLoops/ParallelAndLoops -- --reject     # approval denied
dotnet run --project samples/04-ParallelAndLoops/ParallelAndLoops -- --exhaust    # publisher always fails
```

```
Report 528100621 pipeline started, session d629048a-…
source warehouse ready
source crm ready
[notify] Please approve report 528100621 (approve / reject).
source billing ready
approval granted
[notify] Report workflow finished: published:report 528100621 after 3 attempt(s)
Result: published:report 528100621 after 3 attempt(s)
Publish attempts: 3
```

Each run uses a fresh random report id (approval/delay awaiter ids embed it,
so leftover sessions from earlier demo runs cannot interfere). Override with
`--report=N`. Connection string: env `ConnectionStrings__Reports`, else the
docker-compose default (`Database=rxsm_reports`).

## The three patterns

### `WhenAll` branches must persist their own result

```csharp
.WhenAll((run, scope) => run.Parameters.Sources.Select((source, index) =>
    scope.BeginScope($"source-{source}")
        .StopAndWait<SourceReady>("Ready", new SourceReadyAwaiter(source))
        .Select(_ => $"ready:{source}")
        .Persist($"Ready#{index}")))
```

Each branch runs in its own scope (`source-crm`, …) and **persists its result
as `Ready#{index}` inside that scope**. This is not optional decoration:
without the per-branch `Persist`, branch #1's completion is not recorded
anywhere. When source #2's event arrives, the flow replays — and without the
persisted step it doesn't know #1 already finished. (This exact bug bit
during the development of this sample; Wisk's parallel-step control persists
every branch the same way.) Note the checkpoint id must differ from
`StopAndWait`'s own state id (`"Ready"`) — step ids collide otherwise.

### Nested controls via `BeginScope`

`ApprovalControl.RequestApproval(scope, reportId)` is a plain method returning
`IFlow<bool>`, composed by the parent as
`approvalControl.RequestApproval(scope.BeginScope("approval"), …)`.
Everything inside (steps, awaiter registrations) is namespaced under
`approval.…`, so the sub-flow can be reused in any parent without collisions —
the production pattern behind Wisk's module steps.

### `Loop` with replay guards

```csharp
scope.Loop("publish",
    iterationScope => iterationScope.StartFlow(run)
        .SelectAsync(async (r, sc) => /* publish once, guarded */)
        .Persist("AttemptOutcome")
        .Select((outcome, sc) => IsLast(outcome) ? sc.StartFlow(outcome)
            : /* schedule delay, park on DelayElapsed */),
    outcome => IsLast(outcome))
```

Iteration *n* runs in recursive scope `publish-{n}`; the exit predicate ends
the loop on success or when the attempt budget is spent. Two guards keep
replays honest: the publish call is checkpointed by `Persist("AttemptOutcome")`
right after it, and the delay scheduling checks `TryGetStep("RetryScheduled")`
before scheduling — so a resume replays outcomes, it doesn't republish or
double-schedule timers. The attempt counter itself comes back in the
publisher's outcome, not from workflow-local state (which a resume would reset).

`FinallyAsync` runs after *every* handling, including parks — gate side
effects on its `isExecuted` flag.

## Files

| File | Role |
|---|---|
| `ReportWorkflow.cs` | Pipeline: `WhenAll` → approval → publish `Loop` |
| `ApprovalControl.cs` | Nested sub-flow in a child scope |
| `ReportEvents.cs` | `SourceReady` / `ApprovalDecided` / `DelayElapsed` + awaiters |
| `ReportServices.cs` | Scheduler (real/manual), fake publisher, notifier |
| `ReportBootstrapper.cs` | EF chain + awaiter handlers + dispatcher |
| `ReportRunner.cs` | Start / deliver source / decide / wait result |
| `Program.cs` | Demo modes (`--reject`, `--exhaust`, `--report=N`) |

## Tests

```bash
dotnet test samples/04-ParallelAndLoops/ParallelAndLoops.Tests --filter Category=Fast   # EF InMemory
dotnet test samples/04-ParallelAndLoops/ParallelAndLoops.Tests --filter Category=Slow   # Testcontainers PostgreSQL
```

Facts: approved report publishes after exactly 3 attempts (manual scheduler
advances the two retry delays); rejected report publishes nothing; exhausted
loop stops at `MaxPublishAttempts`.

## AI adaptation guide

- More parallel branches? Add names to `Sources` — branch scopes, awaiter ids
  and `Ready#{index}` checkpoints scale automatically. Keep the per-branch
  `Persist`.
- Different retry policy (backoff, jitter)? Change only the iteration body;
  keep the `AttemptOutcome`/`RetryScheduled` guards.
- Turn the approval control into a reusable package component? It's already
  dependency-injected (`INotifier`); give it its own project and register it
  wherever composed.
- Fan-out/fan-in over *dynamic* branch sets (from data, not parameters)? Build
  the branch flows from the incoming element with the
  `WhenAll((element, scope) => …)` factory overload, as here.

## Try breaking it

- Remove `.Persist($"Ready#{index}")` from a branch and deliver sources one by
  a time: the workflow misbehaves on replays (branches "forget" they fired).
- Approve before all sources are ready: the approval awaiter is not
  registered yet, so the decision is dropped — events only resume flows that
  are already parked on them (deliver-then-park races are a host concern;
  see samples 02/09 for buffering patterns).
- Set `FailFirstAttempts` higher than `MaxPublishAttempts` in the test
  publisher: the loop ends with `failed:publish exhausted …` instead of
  publishing.
