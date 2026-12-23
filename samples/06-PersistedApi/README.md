# 06 — PersistedApi (ASP.NET Core + restart-resume)

An approval-request workflow hosted as a minimal HTTP API:

```
POST /api/sessions                                start an approval
POST /api/sessions/{sessionId}/decision           deliver the decision
GET  /api/sessions/{sessionId}                    status / result
GET  /health
```

Sessions live in PostgreSQL (EF + Npgsql, `xmin` concurrency token — the
usual setup from samples 02–05). **Kill the process at any point and restart
it: in-flight approvals resume from the database**, because a session's
parked state, steps, and awaiters are all persisted — the HTTP layer holds
no workflow state in memory.

The workflow races an approver's `ApprovalDecided` event against a
scheduler-produced `ApprovalTimeout` (`WhenAny`, sample 03's pattern).

## Run

```bash
docker compose up -d postgres        # from the repo root, host port 15432
dotnet run --project samples/06-PersistedApi/PersistedApi
```

The API listens on `http://127.0.0.1:5180` (override with
`ASPNETCORE_URLS`). Connection string: configuration
`ConnectionStrings:Approvals` (env `ConnectionStrings__Approvals`), else the
docker-compose default (`Database=rxsm_approvals`).

```powershell
# PowerShell
$base = "http://127.0.0.1:5180"
$s = Invoke-RestMethod -Method Post "$base/api/sessions" -ContentType "application/json" `
  -Body '{"requestId":42,"title":"Laptop","amount":2500,"timeoutSeconds":120}'
$s.sessionId
Invoke-RestMethod "$base/api/sessions/$($s.sessionId)"                    # InProgress
Invoke-RestMethod -Method Post "$base/api/sessions/$($s.sessionId)/decision" -ContentType "application/json" `
  -Body '{"requestId":42,"approved":true}'
Invoke-RestMethod "$base/api/sessions/$($s.sessionId)"                    # Completed / approved:42
```

```bash
# bash + curl
curl -s -X POST localhost:5180/api/sessions -H 'Content-Type: application/json' \
  -d '{"requestId":42,"title":"Laptop","amount":2500,"timeoutSeconds":120}'
curl -s -X POST localhost:5180/api/sessions/<sessionId>/decision -H 'Content-Type: application/json' \
  -d '{"requestId":42,"approved":true}'
curl -s localhost:5180/api/sessions/<sessionId>
```

Decision events are routed by `requestId` (the awaiter id is
`approval-{requestId}`), so the decision body carries it; `sessionId` in the
route is echoed for REST symmetry and logging. Result strings:
`approved:{requestId}`, `rejected:{requestId}:{reason}`, `timeout:{requestId}`.

**Restart demo:** start a session, stop the API (Ctrl+C), start it again,
then `GET` the session or deliver the decision — the workflow resumes from
PostgreSQL exactly where it parked. (The timeout timer itself is in-memory
in this sample — see sample 11 for durable Quartz scheduling.)

## Design notes

- `WorkflowManager` is resolved from DI per request; handlers are thin:
  translate HTTP → typed event → `HandleEvent`, read status via `GetStatus`
  (`InProgress`/`Completed`/`Failed`/`Cancelled`, `null` → 404) and fetch the
  result via `GetResult` *only* once completed (it polls by design — don't
  block an HTTP request on it; long-poll or webhook instead in production).
- `DbContextOptions` are resolved from DI everywhere (bootstrapper +
  handlers), never captured — that single choice is what lets tests swap
  EF InMemory ↔ Testcontainers PostgreSQL without touching app code.
- Ensuring the schema at startup (`EnsureCreatedAsync`) is a *demo*
  convenience; production uses EF migrations.
- `POST /decision` returns 202: the decision is delivered synchronously by
  `HandleEvent`, but the workflow result is read back via `GET` — the
  standard async-resource shape.

## Files

| File | Role |
|---|---|
| `Program.cs` | Minimal API: endpoints, DI, startup |
| `ApprovalWorkflow.cs` | Decision-vs-timeout race |
| `ApprovalEvents.cs` | `ApprovalDecided` / `ApprovalTimeout` + awaiters |
| `ApprovalBootstrapper.cs` | EF chain + dispatcher (API-ready `AddApprovalWorkflow`) |
| `ApprovalRunner.cs` | Start / decide / status / result operations |
| `ApprovalDbContext.cs`, `ApprovalContext.cs` | EF persistence (`xmin` token) |

## Tests

```bash
dotnet test samples/06-PersistedApi/PersistedApi.Tests --filter Category=Fast   # WebApplicationFactory + EF InMemory
dotnet test samples/06-PersistedApi/PersistedApi.Tests --filter Category=Slow   # WebApplicationFactory + Testcontainers PostgreSQL
```

Facts (over real HTTP): approve flow (`InProgress` → `Completed`/`approved:101`),
reject with reason, scheduler timeout, unknown session → 404. Slow adds the
proof that matters: **a result decided before a factory restart is still
readable after it** (`RestartSurvival_ResultSurvivesProcessRestart`) — the
host is replaced, the PostgreSQL container (and thus every session) is not.

## AI adaptation guide

- New event type from HTTP? Add event + awaiter, register
  `AddAwaiterHandler`, add one endpoint that calls `HandleEvent`. Keep the
  workflow transport-free.
- Need push instead of polling `GET`? On completion (`GetStatus` ==
  `Completed` after handling, or a `Finally` hook) call your webhook/
  SignalR notifier — don't hold HTTP requests open on `GetResult`.
- Auth: this sample is intentionally unauthenticated for local learning.
  In production put API-key/JWT auth in front of `/decision` — anyone who
  can POST a decision controls the workflow.
- Multiple instances behind a load balancer? Sessions are in PostgreSQL and
  `xmin` optimistic concurrency serializes competing handlings (with the
  manager's built-in retry) — scale the API freely; only the in-memory
  scheduler timers are per-instance (sample 11 fixes that too).

## Try breaking it

- `GET` a random GUID → 404.
- Deliver a decision twice: the second lands on a completed session and
  changes nothing (read the result back to confirm).
- Decide a `requestId` that was never started: accepted (202), delivered
  nowhere — no session is parked on that awaiter.
- Restart the API between start and decision (see above) — the whole point.
