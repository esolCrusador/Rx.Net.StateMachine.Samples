# 09 — RabbitMqIntegration (thin adapter + buffered publish)

The order saga from sample 02, with its integration events travelling over
RabbitMQ instead of in-process fakes:

- workflow publishes `order.created` / `order.completed` / `order.failed`
  to the `rxsm.events` topic exchange;
- the payment service's `payment.result` messages are consumed by a thin
  adapter and delivered as `PaymentResultReceived` events
  (`WorkflowManager.HandleEvent`);
- publishes are **session-buffered**: steps only buffer into a scoped
  queue, flushed by the `BeforePersist` hook when the handling's state is
  saved — messages never escape for work that failed to persist.

The adapter here is a deliberately small wrapper over the official
**RabbitMQ.Client** (v7). Production Wisk goes through
**EsoTech.MessageQueue** (`EsoTech.MessageQueue.RabbitMQ`) behind the same
shape (`IMessageQueueSession.FlushMessages()` on `BeforePersist`) — swap
the inner adapter and the workflow does not change. This sample keeps the
adapter visible (100 lines) so you can see exactly what the production
version abstracts away: connection/channel lifecycle, exchange/queue
declaration, JSON + persistent properties, ack-after-handle consumption.

## Run

```bash
docker compose up -d rabbitmq postgres   # from the repo root
dotnet run --project samples/09-RabbitMqIntegration/RabbitMqIntegration            # paid via broker
dotnet run --project samples/09-RabbitMqIntegration/RabbitMqIntegration -- --decline
dotnet run --project samples/09-RabbitMqIntegration/RabbitMqIntegration -- --timeout
```

```
Order bdef9de2-… started, session 65a21f00-…
Published payment.result to the broker.
Saga result: paid:bdef9de2-…
```

Ports on this setup: broker AMQP **25672** (management UI 35672) and
PostgreSQL **15432** — remapped from the defaults so the samples coexist
with a local RabbitMQ/PostgreSQL dev stack (see `docker-compose.yaml`).
Override via env `RABBITMQ_HOST/PORT/USER/PASSWORD` and
`ConnectionStrings__Orders`. Watch traffic in the management UI
(guest/guest): exchange `rxsm.events`, queue `rxsm.payment-results`.

## How the pieces fit

```
RabbitOrderWorkflow ──PublishAsync──▶ BufferedMessageQueue (scoped, in-handling)
                                          │ FlushAsync via BeforePersist hook
                                          ▼
                                     RabbitMqMessageQueueAdapter ──▶ rxsm.events (topic)
Payment service ──payment.result──▶ rxsm.events ──▶ rxsm.payment-results queue
                                          │ AsyncEventingBasicConsumer
                                          ▼
                        handler: PaymentResultReceived -> WorkflowManager.HandleEvent
```

Key details:

- **Buffering**: `BufferedMessageQueue` is scoped to one handling. Steps
  buffer; `.BeforePersist((sp, _) => sp.GetRequiredService<BufferedMessageQueue>().FlushAsync())`
  flushes right before session persistence. If persistence fails/rolls
  back, the buffer dies with the handling — no phantom `order.created` for
  an order that never saved. (Flush itself is not transactional with the
  DB write — a crash between broker publish and DB commit can duplicate;
  consumers must be idempotent, and they are: awaiters are.)
- **DI shape**: the buffer's constructor needs the *inner* adapter, but the
  buffer is itself registered as `IMessageQueueAdapter` — depending on the
  interface directly creates a DI cycle (observed live while building this
  sample: workflow resolution hung). The sample breaks it with a tiny
  `InnerMessageQueueAdapter` holder. Copy that shape.
- **Ack after handle**: the consumer acks only after `HandleEvent`
  completes; failures nack with `requeue: false` (poison messages don't
  loop; add a DLQ in production). Duplicate deliveries are safe — a
  completed/parked session simply replays on its persisted steps.
- **Timeouts still come from a scheduler** (in-process timer here; durable
  version is sample 11) and enter as typed events — the broker carries
  domain events, time stays an adapter concern.
- **Trace headers**: publishes stamp a W3C `traceparent` header when an
  ambient `Activity.Current` exists — forwarding only, no new
  ActivitySource. Full tracing is deferred to a later opt-in phase (see
  `AGENTS.md`). Note RabbitMQ.Client v7 removed `DispatchConsumersAsync`
  (consumers are async by default) — don't copy v6-era snippets blindly.

## Files

| File | Role |
|---|---|
| `MessageQueueAdapter.cs` | `IMessageQueueAdapter`, buffer, recording double, RabbitMQ adapter + consumer |
| `RabbitOrderWorkflow.cs` | Saga with buffered publishes + timeout race |
| `RabbitOrderBootstrapper.cs` | EF chain, buffer wiring, `BeforePersist` flush, timeout dispatcher |
| `OrderEvents.cs` | Events incl. published integration events + awaiters |
| `Program.cs` | Demo: real broker consumer + scripted payment service |

## Tests

```bash
dotnet test samples/09-RabbitMqIntegration/RabbitMqIntegration.Tests --filter Category=Fast   # InMemory + recording adapter
dotnet test samples/09-RabbitMqIntegration/RabbitMqIntegration.Tests --filter Category=Slow   # Testcontainers PostgreSQL + RabbitMQ
```

Fast delivers payment results straight to `HandleEvent` and asserts the
buffered routing keys (`order.created`, `order.completed`, `order.failed`)
were flushed. Slow publishes to a real broker container: the *paid* fact
can only pass if publish → queue → consumer → `HandleEvent` all work.

## AI adaptation guide

- Real producer (your payment service)? It publishes the same JSON shape to
  `payment.result` — no workflow changes. Keep the ack-after-handle +
  idempotent-awaiter discipline on both sides.
- Production transport? Register EsoTech.MessageQueue (or your bus) as the
  inner adapter; keep `BufferedMessageQueue` + `BeforePersist` flush.
- Need request/reply or RPC timeouts? Model them as awaited events with a
  scheduler-fed timeout event (samples 02/11) — don't block threads on
  broker replies inside workflow steps.
- Poison-message handling, DLQ, publisher confirms, TLS, HA queues:
  production concerns deliberately omitted from the thin adapter — add
  them in your inner adapter, not in workflow code.

## Try breaking it

- Stop the broker (`docker compose stop rabbitmq`) and run the demo: the
  consumer start fails fast with a connection error — fail-fast is
  intentional here; production adapters usually retry with backoff.
- Publish a duplicate `payment.result` for a completed order (management
  UI or a second `--success` run reusing… new orders each run; craft one
  with a script): the session replays from persisted steps and does **not**
  republish `order.completed` (the `PaymentHandled` checkpoint guard).
- Remove the `BeforePersist` registration: publishes buffer forever and
  never reach the broker — the demo hangs on the payment timeout instead.
  The flush hook is load-bearing.
