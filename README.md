# Rx.Net.StateMachine.Samples

Runnable samples for [Rx.Net.StateMachine](https://github.com/esolCrusador/Rx.Net.StateMachine) —
a .NET state-machine / saga library with Rx-fluent workflows, EF-persisted resumable sessions,
DB-indexed event awaiters, optimistic-concurrency retries, loops, parallelism, and
data-driven (graph-interpreted) workflows.

> **Looking for the library itself?** → https://github.com/esolCrusador/Rx.Net.StateMachine

## Prerequisites

- .NET 10 SDK
- Docker (for PostgreSQL/RabbitMQ samples and Slow tests)
- Node 20+ (only for sample 07, the Angular/Foblex editor)

## Clone (phase A — submodule)

The library currently lives in this repo as a git submodule, so clone recursively:

```bash
git clone --recursive https://github.com/esolCrusador/Rx.Net.StateMachine.Samples.git
# or, if already cloned without submodules:
git submodule update --init --recursive
docker compose up -d   # PostgreSQL + RabbitMQ for the samples that need them
```

### NuGet flip (planned)

Samples reference the library via a switch in `samples/Directory.Build.props`
(`RxSmUseNuGet`). While `false`, samples use `ProjectReference` into
`externals/Rx.Net.StateMachine` — handy for stepping into library code.
Once the library is published to nuget.org (v1.0.0), the switch flips to `true`,
the submodule is removed, and clones no longer need `--recursive`.
Until then, the submodule is the source of truth — do not vendor copies of library code.

## Samples

| # | Sample | You will learn |
|---|--------|----------------|
| 01 | [HelloWorkflow](samples/01-HelloWorkflow) | Smallest possible workflow: non-persistent execution, `Persist`, resume from a serialized state string |
| 02 | [FintechOrderSaga](samples/02-FintechOrderSaga) | Flagship saga on PostgreSQL: awaiting payment events, timeout branch, compensation, graceful cancellation, restart-resume, concurrency (`xmin` optimistic token + retry) |
| 03 | [UserRegistrationDialog](samples/03-UserRegistrationDialog) | Awaiter registration and event routing: `WithAwaiter`, awaiter ids, `matches` predicates |
| 04 | [ParallelAndLoops](samples/04-ParallelAndLoops) | `WhenAll` parallel branches, `Loop` with recursion scopes, nested sub-workflows |
| 05 | [TelegramBot](samples/05-TelegramBot) | Chat dialog over Telegram **polling** (no public endpoint/webhook), plus a zero-config `--simulate` mode |
| 06 | [PersistedApi](samples/06-PersistedApi) | ASP.NET Core minimal API hosting workflows; restart the app mid-flow and it resumes |
| 07 | [FoblexFlowEditor](samples/07-FoblexFlowEditor) | Visual workflow editor in Angular — explicitly recommends **[Foblex Flow](https://github.com/Foblex/f-flow)** as the Angular workflow/node editor — plus a backend that interprets and executes the edited graph |
| 08 | [TestingWorkflows](samples/08-TestingWorkflows) | The Fast/Slow test pattern used by every sample: same tests on EF InMemory (Fast) and Testcontainers PostgreSQL (Slow) |
| 09 | [RabbitMqIntegration](samples/09-RabbitMqIntegration) | Publishing/consuming workflow events over RabbitMQ (`RabbitMQ.Client` adapter, W3C `traceparent` headers) |
| 11 | [QuartzScheduling](samples/11-QuartzScheduling) | Durable scheduling with Quartz.NET (persistent AdoJobStore on Postgres): one-shot timeouts and cron sweeps keyed by session |

Planned later phase: `10-TracingWithOpenTelemetry`.

## Testing standard (every sample)

Each sample ships a `<Sample>.Tests` xUnit + Shouldly project with two tiers over the **same** test classes:

- **Fast** — EF InMemory, logic only, fake chat/scheduler. Runs anywhere in seconds:
  `dotnet test --filter Category=Fast`
- **Slow** — real infrastructure via Testcontainers (PostgreSQL, RabbitMQ where relevant),
  `WebApplicationFactory` + `HttpClient` for the API sample. Requires Docker.

Sample 08 teaches the pattern; the others copy it.

## Maintainer notes

- Sync the library submodule: push library changes first, then
  `git submodule update --remote externals/Rx.Net.StateMachine` and commit the pointer.
- CI (`.github/workflows/build.yml`) checks out submodules recursively and builds/tests samples.
