# 01 — HelloWorkflow

The smallest useful Rx.Net.StateMachine workflow: no database, no DI container,
no persistence provider — just `StateMachine`, a workflow, and an in-memory storage.

## Run

```bash
dotnet run --project samples/01-HelloWorkflow/HelloWorkflow -- Alice
```

Expected output:

```
Hello, Alice!
Welcome aboard, Alice. Your profile is being created...

Phase 1 (start, wait for Continue):  Handled
Serialized state string:            wf:"GreetingWorkflow-v1",s:{Greeted:"Alice"}
Phase 2 (resume from string):       Finished
Final result:                       Alice was greeted
```

## What it teaches

- `Workflow<TSource>` — a workflow is an Rx pipeline (`IFlow<TSource>`) terminating in `IFlow<string?>`
- `.Persist("Greeted")` — completed steps are recorded in the session; resuming does **not** re-execute them
- `.StopAndWait().For<TEvent>(...)` — park the workflow until an external event arrives
- `IEventAwaiter<TEvent>` — the awaiter id that routes an event to waiting sessions
  (in EF-backed samples this id is indexed in the database)
- Serializing/resuming a session via `StateMachineScope.GetStateString()` +
  `StateMachine.ParseSessionState(...)` — the non-persistent path (later samples use EF + PostgreSQL instead)
- After `StopAndWait`, the flow carries the **event**, not the previous value —
  persisted steps are how you get earlier data back (`TryGetStep`)

```mermaid
flowchart LR
    start["Start (name)"] --> greet["Greet + Persist(Greeted)"]
    greet --> wait["StopAndWait ContinuePressed"]
    wait -->|"resume from state string\n+ ForceAddEvent"| welcome["Welcome (TryGetStep Greeted)"]
    welcome --> done["Finished: 'Alice was greeted'"]
```

## Files

| File | Role |
|---|---|
| `HelloWorkflow/Program.cs` | Entry point (3 lines of real work) |
| `HelloWorkflow/GreetingWorkflow.cs` | Workflow, event, awaiter |
| `HelloWorkflow/GreetingRunner.cs` | Non-persistent storage wiring + resume demo |
| `HelloWorkflow.Tests/` | Fast tests (xUnit + Shouldly, no infrastructure) |

## AI adaptation guide

Copy this sample when you need pure pipeline semantics without persistence.
To make it yours: (1) replace the greeting steps in `GreetingWorkflow.Execute`,
(2) replace `ContinuePressed`/`ContinueAwaiter` with your event + awaiter id,
(3) keep `Persist(...)` on every step whose side effects must not repeat on resume.

## Try breaking it

- Remove `.Persist("Greeted")` — the resume phase throws, showing why persisted steps matter.
- Change the awaiter id in `ContinueAwaiter` only — the event no longer matches the waiting session.

## Tests

```bash
dotnet test samples/01-HelloWorkflow/HelloWorkflow.Tests --filter Category=Fast
```
