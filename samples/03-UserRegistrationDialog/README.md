# 03 — UserRegistrationDialog (awaiters)

A multi-step chat registration dialog persisted in PostgreSQL. This sample is
the **awaiters** showcase: how a workflow parks on typed external events —
filtered by <c>IEventAwaiter</c> identity and by an optional <c>matches</c>
predicate — while the host turns messages/buttons/timers into
<see cref="WorkflowManager{TContext}.HandleEvent"/> calls.

Concepts: `IEventAwaiter<T>` + `AddAwaiterHandler`, `StopAndWait` with a
matches predicate, `WhenAny` racing user input against a scheduler-produced
timeout, replay-safe side effects (send-once guards).

## Diagram

```mermaid
stateDiagram-v2
    [*] --> AskedName: Persist Initialized\nsend greeting
    AskedName --> NameGiven: BotMessageReceived\n(awaiter message-{chatId}, non-empty)
    NameGiven --> ConfirmRace: send buttons\nschedule RegistrationTimeout
    ConfirmRace --> Registered: ButtonPressed "confirm"\n(awaiter button-{chatId} + predicate)
    ConfirmRace --> TimedOut: RegistrationTimeout\n(awaiter timeout-{chatId})
    Registered --> [*]: result registered:{name}
    TimedOut --> [*]: result timeout
```

(`restart` button presses during the race exist but are filtered out by the
matches predicate — the workflow keeps waiting.)

## Run

```bash
docker compose up -d postgres        # from the repo root, host port 15432
dotnet run --project samples/03-UserRegistrationDialog/UserRegistrationDialog   # success dialog
dotnet run --project samples/03-UserRegistrationDialog/UserRegistrationDialog -- --timeout
```

Default mode sends the name `Alice`, presses the ignored `restart` button,
then `confirm`:

```
[chat 42] Hello! Please enter your name:
[chat 42] Your name is "Alice". Confirm?
[chat 42]   button: Yes, that's me (confirm)
[chat 42]   button: Oops, wrong name (restart)
(pressed 'restart' — ignored by the matches predicate)
[chat 42] Welcome, Alice!
Result: registered:Alice
```

`--timeout` gives the user up to 5 seconds to confirm anything; the
registration times out instead.

Connection string: env `ConnectionStrings__Registration`, else
`Host=127.0.0.1;Port=15432;Database=rxsm_registration;...` (see sample 02's
README for why each sample owns its database name).

## The awaiter pattern (the point of this sample)

1. **Event + awaiter pair.** Each awaited event type gets an
   `IEventAwaiter<T>` whose `AwaiterId` embeds the routing key
   (`message-{chatId}`, `button-{chatId}`, `timeout-{chatId}`). The EF
   bootstrapper indexes waiting sessions by that id, so `HandleEvent`
   finds exactly the session(s) parked on it — no polling, no in-memory maps.
2. **Registration in the bootstrapper:**
   `.AddAwaiterHandler<ButtonPressed>(b => b.WithAwaiter<ButtonAwaiter>())`.
   `WithAwaiter` accepts the awaiter either as a type (constructed from the
   event) or as a factory — both constructors exist on the sample awaiters.
3. **Matches predicate.** `StopAndWait<T>(id, awaiter, matches)` parks the
   flow *and* filters: a `ButtonPressed` with any command other than
   `confirm` does not resume it. The same awaiter id can receive many events;
   only matching ones resume the flow.
4. **Race with `WhenAny`.** Confirm-button and scheduled timeout run as two
   threads; the first to produce a value wins. Data crossing into threads is
   carried by closure over the flow element (the pattern Wisk's
   `ModuleScenarioWorkflow` uses for its cancel branch), because step ids
   inside a `WhenAny` thread are prefixed (`confirm.…`) and outer steps are
   not visible there.

## Replay-safe side effects

When a persisted session resumes, operators between persisted steps
re-execute. A send placed before a `Persist` would therefore repeat on every
resume. The sample guards each send/schedule with
`scope.TryGetStep(checkpoint)` — "send once" means *the checkpoint step right
after the send exists*. Copy this pattern for any non-idempotent step
(charges, emails, …).

## Files

| File | Role |
|---|---|
| `RegistrationEvents.cs` | Events + awaiters (id = routing key) |
| `RegistrationWorkflow.cs` | Dialog flow, guards, `WhenAny` race |
| `RegistrationBootstrapper.cs` | EF chain + awaiter handlers + dispatcher |
| `ChatAndScheduling.cs` | `IChatService`/`IScheduleService` + console/real/manual impls |
| `RegistrationRunner.cs` | Start / send message / press button / wait result |
| `Program.cs` | Scripted demo (`--success`, `--timeout`) |
| `RegistrationDbContext.cs`, `ChatUserContext.cs` | EF persistence (`xmin` token) |

## Tests

```bash
dotnet test samples/03-UserRegistrationDialog/UserRegistrationDialog.Tests --filter Category=Fast   # EF InMemory
dotnet test samples/03-UserRegistrationDialog/UserRegistrationDialog.Tests --filter Category=Slow   # Testcontainers PostgreSQL
```

Facts: success after name+confirm; unrelated buttons ignored until confirm;
timeout fires when the user never confirms. The manual scheduler makes the
timeout deterministic in both tiers.

## AI adaptation guide

- New message type? Add event + awaiter (id from the routing key), register
  `AddAwaiterHandler`, `StopAndWait` it. Never invent a polling loop.
- Several users? Awaiter ids already contain the chat id — sessions stay
  isolated by construction.
- Need "any of these buttons"? Widen the matches predicate, or park on
  several awaiters with `WhenAny`.
- Real Telegram instead of the console fake? See sample 05 — the workflow
  does not change, only the `IChatService` adapter and event producers.

## Try breaking it

- Press `confirm` *before* sending the name: the workflow is parked on
  `message-42`, so nothing happens (filter the output — no welcome).
- Answer with whitespace-only text: the matches predicate rejects it and the
  dialog keeps waiting for a name.
- Kill the process mid-dialog and rerun: the session resumes from PostgreSQL
  on the next event for that chat.
