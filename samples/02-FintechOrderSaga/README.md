# 02 — FintechOrderSaga

The flagship sample: a complete order saga on PostgreSQL — reserve stock, charge a
payment gateway, await the result, with a **timeout branch**, **compensation**
(release stock) on decline/timeout/cancel, **restart-resume**, and **optimistic
concurrency** under duplicate events.

## Run

```bash
docker compose up -d        # PostgreSQL on 127.0.0.1:15432 (avoids clashes with a local PG service)
dotnet run --project samples/02-FintechOrderSaga/FintechOrderSaga            # success (amount 250)
dotnet run --project samples/02-FintechOrderSaga/FintechOrderSaga -- --decline   # gateway declines -> compensation
dotnet run --project samples/02-FintechOrderSaga/FintechOrderSaga -- --timeout   # gateway never answers -> timeout branch
dotnet run --project samples/02-FintechOrderSaga/FintechOrderSaga -- --restart-demo
```

Connection string: env `ConnectionStrings__Orders`, else the compose default
(`Host=127.0.0.1;Port=15432;Database=rxsm_orders;Username=postgres;Password=postgres`).
Each database-backed sample uses its own database (`rxsm_orders`, `rxsm_registration`, …)
because the demos call `EnsureCreated()` — which is a no-op once *any* tables exist.

In `--restart-demo` the DI container is disposed mid-order and rebuilt against the same
database; the saga finishes from persisted state. One honest simplification: the demo's
scheduler is an in-memory timer that survives the simulated restart — in production the
timer is external and durable (that is exactly sample 11, Quartz scheduling).

## How the saga works

```mermaid
flowchart TD
    start["Start order (Persist Initialized)"] --> any{"WhenAny: first finisher wins"}
    any --> main["Reserve stock (Persist)\nCharge gateway (Persist)\nAwait PaymentResultReceived"]
    any --> timeout["Schedule PaymentTimeoutReached\nAwait it (scheduler = event producer)"]
    any --> cancel["Await SessionCancelled"]
    main -->|paid| doneP["paid:{orderId}"]
    main -->|declined| comp1["Release stock → failed:…"]
    timeout --> comp2["Release stock → failed: payment timeout"]
    cancel --> comp3["Release stock → cancelled:…"]
```

Key mechanics, all visible in `OrderWorkflow.cs`:

- **Parameters are persisted first** (`Persist("Initialized")`): on resume the workflow
  re-executes without its original source value, and the persisted step hands it back.
- **Every side effect is followed by `Persist`** (reserve, charge, schedule timeout), so
  a restart or a late duplicate event never repeats it.
- **Awaiters route by id**: `PaymentResultAwaiter(orderId)` registers an awaiter row in
  PostgreSQL; `HandleEvent` finds exactly the waiting session (see sample 03).
- **Timeouts are just events**: the scheduler produces `PaymentTimeoutReached` after a
  delay; the workflow cannot tell a timer from a message broker message. Sample 11
  swaps this timer for durable Quartz triggers — workflow code unchanged.
- **Cancellation is a branch, not an exception**: `CancelSession` delivers
  `SessionCancelled` into the `WhenAny`, which compensates and finishes gracefully.
- **Concurrency**: there's a PostgreSQL `xmin` optimistic token on the session row.
  Parallel duplicate events collide, one wins, the others retry via
  `WorkflowManager`'s Polly policy — the gateway is charged **exactly once**
  (proved by the Slow-tier hammer test).

## vs MassTransit Sagas — what's different here

| Aspect | This sample |
|---|---|
| Workflow definition | Rx pipeline (`SelectAsync`/`Persist`/`StopAndWait`/`WhenAny`) — sequential code with branches, not per-event state handlers |
| Timeout | Just another awaited event produced by any scheduler/transport |
| Compensation | Ordinary subsequent steps on the failure paths, in the same pipeline |
| Data-driven graphs | Steps can be built at runtime from a graph (samples 04/07) — MassTransit sagas are fixed code |
| Transport lock-in | None: HTTP, RabbitMQ (09), Quartz (11), Telegram (05) all just call `HandleEvent` |
| Honest trade-off | MassTransit wins on bus/messaging ecosystem, dashboards, and community size — this library wins on dynamic workflows and pipeline expressiveness |

## Files

| File | Role |
|---|---|
| `FintechOrderSaga/Program.cs` | Demo modes |
| `FintechOrderSaga/OrderSagaBootstrapper.cs` | EF/PostgreSQL + awaiter + workflow wiring (mirrors Wisk) |
| `FintechOrderSaga/OrderWorkflow.cs` | The saga |
| `FintechOrderSaga/OrderSagaDbContext.cs` | `ConfigureSessions` + `xmin` concurrency token |
| `FintechOrderSaga/OrderEvents.cs` | Events + awaiters |
| `FintechOrderSaga/SagaServices.cs` | Fake inventory/gateway + schedulers |
| `FintechOrderSaga.Tests/` | Fast (InMemory) + Slow (Testcontainers PostgreSQL) tests |

## AI adaptation guide

Copy this sample for any "wait for external result with timeout + compensation" flow.
Change: (1) the three steps in `MainFlow`, (2) event/awaiter types + registrations in
`OrderSagaBootstrapper` (keep ids session-scoped), (3) your scheduler behind
`ISagaScheduler`. Keep the `Persist` after every side effect.

## Tests

```bash
dotnet test samples/02-FintechOrderSaga/FintechOrderSaga.Tests --filter Category=Fast   # logic, seconds
dotnet test samples/02-FintechOrderSaga/FintechOrderSaga.Tests --filter Category=Slow   # Testcontainers PostgreSQL (Docker)
```
