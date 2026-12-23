using Microsoft.Extensions.Logging;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace TelegramBot;

/// <summary><see cref="IChatService"/> over a real Telegram bot client.</summary>
public sealed class TelegramChatService(TelegramBotClient client) : IChatService
{
    public async Task SendAsync(long chatId, string text)
    {
        await client.SendMessage(chatId, text);
    }

    public async Task SendButtonsAsync(long chatId, string text, IReadOnlyCollection<(string Command, string Label)> buttons)
    {
        var markup = new InlineKeyboardMarkup(
            buttons.Select(b => new[] { InlineKeyboardButton.WithCallbackData(b.Label, b.Command) }));

        await client.SendMessage(chatId, text, replyMarkup: markup);
    }
}

/// <summary>
/// Long-polling adapter — the ONLY inbound transport in this sample.
/// <list type="bullet">
/// <item>Polling only: <c>StartReceiving</c> + <c>DeleteWebhook</c> on start.
/// No webhook endpoint, no public URL, nothing to expose.</item>
/// <item>Thin mapping: Telegram updates → typed events → <c>HandleEvent</c>.</item>
/// <item><c>/start</c> starts a feedback dialog (once per chat until it finishes).</item>
/// </list>
/// </summary>
public sealed class TelegramPollingAdapter(
    IServiceProvider services,
    Func<long, Task> ensureUserAsync,
    ILogger<TelegramPollingAdapter> logger)
{
    private readonly Dictionary<long, Guid> _activeSessions = [];
    private readonly Lock _lock = new();

    public async Task StartAsync(TelegramBotClient client, CancellationToken cancellationToken = default)
    {
        // Polling and webhooks are mutually exclusive in Telegram's API:
        // make sure no webhook is registered before polling.
        await client.DeleteWebhook(cancellationToken: cancellationToken);

        client.StartReceiving(
            HandleUpdateAsync,
            HandleErrorAsync,
            receiverOptions: new ReceiverOptions { AllowedUpdates = [UpdateType.Message, UpdateType.CallbackQuery] },
            cancellationToken: cancellationToken);

        logger.LogInformation("Telegram polling started.");
    }

    private async Task HandleUpdateAsync(ITelegramBotClient botClient, Update update, CancellationToken cancellationToken)
    {
        try
        {
            switch (update.Type)
            {
                case UpdateType.Message when update.Message?.Text is { } text:
                {
                    var chatId = update.Message.Chat.Id;
                    if (text == "/start")
                    {
                        await StartDialogIfNeededAsync(chatId, cancellationToken);
                    }
                    else
                    {
                        await FeedbackRunner.SendMessageAsync(services, chatId, text, cancellationToken);
                    }
                    break;
                }
                case UpdateType.CallbackQuery when update.CallbackQuery is { } query && query.Data is { } data:
                {
                    var chatId = query.Message?.Chat.Id ?? query.From.Id;
                    await FeedbackRunner.PressButtonAsync(services, chatId, data, cancellationToken);
                    await botClient.AnswerCallbackQuery(query.Id, cancellationToken: cancellationToken);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to handle Telegram update {UpdateId}", update.Id);
        }
    }

    private Task HandleErrorAsync(ITelegramBotClient botClient, Exception exception, CancellationToken cancellationToken)
    {
        logger.LogError(exception, "Telegram polling error.");
        return Task.CompletedTask;
    }

    private async Task StartDialogIfNeededAsync(long chatId, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_activeSessions.ContainsKey(chatId))
            {
                return;
            }
        }

        await ensureUserAsync(chatId);

        var sessionId = await FeedbackRunner.StartAsync(services, chatId, cancellationToken: cancellationToken);

        lock (_lock)
        {
            _activeSessions[chatId] = sessionId;
        }

        // Cleanup in the background: once the dialog finishes, /start may begin a new one.
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await FeedbackRunner.WaitForResultAsync(services, sessionId, CancellationToken.None);
                logger.LogInformation("Feedback dialog for chat {ChatId} finished: {Result}", chatId, result);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Feedback dialog for chat {ChatId} failed", chatId);
            }
            finally
            {
                lock (_lock)
                {
                    _activeSessions.Remove(chatId);
                }
            }
        }, CancellationToken.None);
    }
}
