# 05 — TelegramBot (long polling only)

A feedback bot (`/start` → rate 1–5 with inline buttons → optional comment →
done, with a timeout) whose dialog is a persisted Rx.Net.StateMachine
workflow. The transport is a **thin adapter**: Telegram updates become typed
events, outbound workflow messages become Telegram sends. The workflow itself
(a sibling of sample 03's dialog) knows nothing about Telegram.

**Polling only — by design.** The bot uses `StartReceiving` (long polling)
and calls `DeleteWebhook` on startup. There is **no webhook endpoint, no
public URL, no tunnel/ngrok** anywhere in this sample: polling works behind
NAT/firewalls and needs zero public exposure. If you fork this and add a
webhook, think about authentication first — an unauthenticated webhook that
feeds `HandleEvent` is an open control plane.

## Run

Simulate (default — no token, no Telegram account):

```bash
docker compose up -d postgres        # from the repo root, host port 15432
dotnet run --project samples/05-TelegramBot/TelegramBot                 # rate5 + comment
dotnet run --project samples/05-TelegramBot/TelegramBot -- --simulate-timeout
```

```
[chat 1001] How was your experience?
[chat 1001]   button: 5 (rate5)
Feedback session … started (mode --simulate).
[chat 1001] Thanks! Add a comment, or send /skip.
[chat 1001] Feedback saved. Thank you!
Result: feedback:5:Loved it!
```

Real bot:

1. Talk to [@BotFather](https://t.me/BotFather) → `/newbot` → copy the token.
2. Set it (see `.env.example` — never commit it):

   ```powershell
   $env:TELEGRAM_BOT_TOKEN = "<token>"
   ```

3. Run:

   ```bash
   dotnet run --project samples/05-TelegramBot/TelegramBot -- --real
   ```

4. Open your bot in Telegram, send `/start`, rate, comment. Ctrl+C stops.

Without the token, `--real` prints these instructions and exits — there is
no way to accidentally run a half-configured bot.

Connection string: env `ConnectionStrings__Telegram`, else the docker-compose
default (`Database=rxsm_telegram`).

## How it fits together

```
Telegram cloud ──long polling──▶ TelegramPollingAdapter ──/start──▶ FeedbackRunner.StartAsync
                                      │ messages ──▶ HandleEvent(BotMessageReceived)
                                      │ callbacks ─▶ HandleEvent(ButtonPressed)
Workflow ◀── PostgreSQL sessions ─────┘
Workflow ──▶ IChatService ──▶ TelegramChatService ──▶ TelegramBotClient.SendMessage
Workflow ──▶ IScheduleService ──▶ FeedbackTimeout event (after Timeout)
```

- `TelegramPollingAdapter` — polling lifecycle, update→event mapping,
  `/start` handling (one active dialog per chat; sends `/start` again while
  active are ignored, other messages flow into the open dialog), background
  result-waiting that frees the chat slot when the dialog finishes.
- `TelegramChatService` — `IChatService` over `TelegramBotClient`
  (inline keyboards from `(Command, Label)` pairs; callback data = command).
- `FeedbackWorkflow` — the dialog: buttons → comment, racing a timeout.
  Identical in simulate and real mode; only the `IChatService` behind it swaps.
- `TelegramDialogBootstrapper` — EF chain + awaiter handlers + the scheduler
  dispatcher (pattern from samples 02/03).

Restart safety: sessions live in PostgreSQL. Kill the bot mid-dialog,
restart it, and the user's next message/button resumes the persisted dialog
(the adapter's in-memory "active chats" map only prevents duplicate
`/start`s within one process lifetime).

## Files

| File | Role |
|---|---|
| `FeedbackWorkflow.cs` | Rating→comment dialog with timeout race |
| `FeedbackEvents.cs` | `BotMessageReceived` / `ButtonPressed` / `FeedbackTimeout` + awaiters |
| `TelegramPollingAdapter.cs` | Long polling, update mapping, `/start` lifecycle |
| `ChatAndScheduling.cs` | `IChatService`/`IScheduleService` + console/real/manual impls |
| `TelegramDialogBootstrapper.cs` | EF chain + dispatcher |
| `FeedbackRunner.cs` | Start / deliver message / press button / wait result |
| `Program.cs` | `--simulate` (default), `--simulate-timeout`, `--real` |

## Tests

```bash
dotnet test samples/05-TelegramBot/TelegramBot.Tests --filter Category=Fast   # EF InMemory
dotnet test samples/05-TelegramBot/TelegramBot.Tests --filter Category=Slow   # Testcontainers PostgreSQL
```

Facts (workflow level, manual scheduler): rate+comment completes with
`feedback:4:Pretty good`; `/skip` completes with `skipped`; no comment before
the deadline completes with `timeout`. The real Telegram transport is not
exercised in tests — it's a thin mapping over the same runner calls.

## AI adaptation guide

- New command (`/help`, `/status`)? Map it in `HandleUpdateAsync` to a typed
  event (or a runner call) — never branch inside the workflow on raw
  Telegram types.
- Multiple simultaneous dialogs per chat? Awaiter ids embed the chat id;
  add a dialog-kind segment (`message-{chatId}-feedback`) and track sessions
  by `(chatId, kind)`.
- Need to edit/delete messages, reactions, media? Extend `IChatService`
  with new methods; the workflow only sees your abstractions.
- Production hardening this sample deliberately omits: token via secret
  store (never in env files committed to git), rate-limit backoff in the
  polling error handler, graceful drain on shutdown, and webhook-secret
  validation *if* you ever move off polling.

## Try breaking it

- Send a message before `/start` in real mode: nothing happens — no session
  is parked on `message-{chatId}` yet.
- Press a rating button twice: the second press lands after the workflow
  moved to the comment step (different awaiter) and is ignored.
- Kill the process after rating, restart, send the comment: the dialog
  resumes from PostgreSQL and completes.
