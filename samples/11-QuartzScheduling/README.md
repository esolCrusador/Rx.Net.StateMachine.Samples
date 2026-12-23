# 11 — QuartzScheduling

Durable, restart-proof scheduling for workflows: a booking that needs
periodic reminders and a hard deadline, driven by **Quartz.NET jobs in a
persistent store** instead of in-memory timers.

> **Honest note on Quartz vs. Wisk:** inside Wisk (the production system this
> library was extracted from) scheduling is handled by a dedicated internal
> *Scheduler* microservice, not Quartz. Quartz.NET with a persistent
> `AdoJobStore` is the right *public, self-contained* choice for a sample:
> one library, one database, no extra service to deploy. The workflow-facing
> surface here is a three-method interface (`schedule deadline / schedule cron
> / delete all`), so swapping Quartz for a Scheduler-service client changes
> only the implementation — the workflow code stays identical.

## What it teaches

- **Time as events.** A one-shot deadline job and a cron reminder job deliver
  ordinary events (`BookingDeadlineReached`, `ReminderDue`) through the same
  `WorkflowManager.HandleEvent` path as external messages. Workflows never
  call `Task.Delay`.
- **Triggers keyed by entity.** Job/trigger keys are `deadline-{bookingId}` /
  `reminder-{bookingId}` in group `bookings`, so cleanup — and debugging in
  `qrtz_triggers` — is per-booking and obvious.
- **Cleanup is part of the contract.** Every ending (confirmed / reminders
  exhausted / deadline) deletes the booking's jobs and triggers. The tests
  assert this directly in `QRTZ_TRIGGERS`.
- **Stateless jobs, stateful workflow.** The cron trigger recurs by itself;
  the job just forwards ticks. The workflow counts reminders with its
  `Loop` recursion depth — persisted, replay-safe, no sequence numbers in
  job data. (See "Traps hit while building this sample" below for why the
  job must not reschedule itself.)
- **Restart survival.** `AdoJobStore` lives in the same PostgreSQL database
  as the session tables. Kill scheduler + host, start fresh ones against
  the same DB, and the cron trigger resumes firing into the resumed
  workflow. The Slow tier proves exactly this.

```mermaid
flowchart TD
    Start([Start booking]) --> Notify[Notify "booking confirmed"]
    Notify --> Sched[Schedule deadline job<br/>+ cron reminder job]
    Sched --> Race{WhenAny}
    Race -->|BookingConfirmed| Done1[confirmed:{id}]
    Race -->|ReminderDue × N<br/>Loop, depth = count| Exp1{"count = MaxReminders?"}
    Exp1 -->|no| Race
    Exp1 -->|yes| Done2[expired:{id}:reminders-N]
    Race -->|BookingDeadlineReached| Done3[expired:{id}:deadline]
    Done1 --> Clean[DeleteAll triggers]
    Done2 --> Clean
    Done3 --> Clean
```

## Run it

Requires the root `docker-compose.yaml` Postgres (host port **15432**):

```powershell
docker compose up -d postgres
dotnet run --project samples/11-QuartzScheduling/QuartzScheduling
```

| Mode | Flag | Behaviour |
|---|---|---|
| Confirm (default) | — | Reminders every 2 s; after the first two, the demo delivers the user's confirmation → `confirmed:{id}` |
| Expire | `--expire` | Never confirms; 3 reminders → `expired:{id}:reminders-3` |
| Deadline | `--deadline` | Deadline after 3 s, cron daily (never fires in-demo) → `expired:{id}:deadline` |

Every mode ends with a cleanup proof line (`booking triggers left in Quartz: 0`)
queried from `qrtz_triggers` for that booking.

Connection string: env var `RXSM_QUARTZ_CONNECTION`, default
`Host=127.0.0.1;Port=15432;Database=rxsm_quartz;Username=postgres;Password=postgres`.
While a demo runs, peek at the store:

```sql
SELECT trigger_name, trigger_group, next_fire_time FROM qrtz_triggers;
```

## Tests

```powershell
dotnet test samples/11-QuartzScheduling/QuartzScheduling.Tests --filter "Category=Fast"   # RAMJobStore + EF InMemory
dotnet test samples/11-QuartzScheduling/QuartzScheduling.Tests --filter "Category=Slow"   # AdoJobStore + Testcontainers PostgreSQL
```

Same three facts in both tiers (confirm after reminders, reminders exhausted,
deadline reached). Fast uses a real RAM Quartz scheduler with a 1-second cron —
a few real seconds per fact. Slow adds the two persistent-only facts:
**host restart** (scheduler + DI container replaced; reminders continue,
confirmation still completes) and **trigger cleanup** asserted in
`QRTZ_TRIGGERS` after reminder exhaustion.

## Files

| File | Role |
|---|---|
| `BookingReminderWorkflow.cs` | The workflow: notify → schedule → `WhenAny(confirm, reminder loop, deadline)` → cleanup |
| `BookingScheduler.cs` | `IBookingSchedulerActions`, Quartz implementation, job classes, delivery hub, DI job factory, scheduler factory (RAM vs AdoJobStore props) |
| `quartz_tables_postgres.sql` | Vendored Quartz 3.14 PostgreSQL schema (quartznet/quartznet tag `v3.14.0`, Apache-2.0) |
| `QuartzSchema.cs` | Applies the schema script when `qrtz_job_details` is absent |
| `BookingEvents.cs` / `BookingContext.cs` / `BookingDbContext.cs` | Parameters, events + awaiters, EF context (same `xmin` pattern as samples 02–09) |
| `BookingBootstrapper.cs` | `AddBookingSaga(...)` registration |
| `BookingRunner.cs` | Host ops: seed, start, confirm, read result; wires the delivery hub |
| `BookingNotifications.cs` | The workflow's only side effect besides scheduling (console in demo, recording in tests) |
| `Program.cs` | Runnable demo (3 modes) |

## Traps hit while building this sample

- **`EnsureCreated` order.** EF's `EnsureCreated()` no-ops once *any* tables
  exist in the database. Create the EF tables first, apply the Quartz schema
  second — otherwise EF sees `qrtz_*` tables, assumes the DB exists, and your
  session tables never appear.
- **Recreated cron triggers burst-fire.** A first design had the reminder job
  delete + recreate its trigger after each tick (to bump a sequence number in
  job data). A cron trigger created mid-second fires *immediately*, so the job
  looped tens of thousands of times per second. Let the trigger recur; count
  in the workflow (loop depth). Bonus: the earlier self-rescheduling design
  also raced workflow cleanup and could orphan a trigger — stateless jobs
  make that impossible.
- **Quartz 3.x persistent store needs a serializer config.**
  `quartz.serializer.type=json` plus the `Quartz.Serialization.Json` package;
  without it scheduler startup throws.
- **Two-phase scheduler start.** The scheduler must exist before the DI
  container is built (the bootstrapper registers it), but the job factory
  needs the built provider — hence `MutableServiceProviderJobFactory` with a
  settable `Provider`. In a hosted production app,
  `Quartz.Extensions.DependencyInjection`'s
  `MicrosoftDependencyInjectionJobFactory` + `AddQuartzHostedService` removes
  this dance; the jobs and workflow code are unchanged.
- **Quartz version pin.** This sample uses Quartz **3.14.0**, the classic API
  (`StdSchedulerFactory`, `IJobFactory` in `Quartz.Spi`, `ScheduleJob`,
  …). Quartz 4.x reshaped the API drastically (async/ValueTask-style
  everywhere). The integration pattern — persistent store, keyed triggers,
  cleanup — is the same either way; port the three `IBookingSchedulerActions`
  methods when you upgrade.

## Try breaking it

- Set `MaxReminders` huge and the cron to every second, then watch
  `qrtz_triggers`: the reminder row should sit there unchanged (same
  `next_fire_time` cadence) until the booking ends — the job never recreates it.
- Kill the demo process mid-booking (Ctrl+C after a reminder), rerun any mode
  with the same connection string: old triggers remain (cleanup never ran) —
  that's the persistent store doing its job; leftover rows are per-booking
  and deletable by key.
- Remove the cleanup step (`DeleteAllAsync` after the race) and run the Slow
  tests: `Triggers_CleanedUp_AfterReminderExhaustion` fails, showing the
  orphaned rows in `qrtz_triggers`.

## Adapting this to your own code (for AI assistants)

1. Define your entity + parameters with a hard deadline (`TimeSpan`), a cron
   expression, and a max-units count — or swap the cron loop for a simple
   one-shot delay if you only need single timeouts (see sample 09).
2. Implement `IBookingSchedulerActions` over `IScheduler` with your
   entity-keyed naming (`BookingTriggerKeys` pattern) and a `DeleteAllAsync`
   cleanup — always include cleanup; orphaned triggers are the #1 failure mode.
3. Jobs stay one-liners: read the entity id from `JobDataMap`, deliver the
   event through a hub/runner to `WorkflowManager.HandleEvent`. Never put
   workflow logic in jobs.
4. In the workflow, guard scheduling with a `Persist` checkpoint (replay must
   not schedule twice), race your endings with `WhenAny`, and delete triggers
   after the race on *every* path.
5. Counting repeated ticks? Use the `Loop` recursion depth
   (`scope.GetRecoursionDepth()`), not counters in job data and not captured
   variables (they don't survive replay).
6. Persistent store? Apply the vendor schema script when the `qrtz_job_details`
   table is absent, set `quartz.serializer.type=json`, and create EF tables
   **before** the Quartz schema if you share one database.
