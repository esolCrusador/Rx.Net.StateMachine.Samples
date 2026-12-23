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
