using Rx.Net.StateMachine.Events;

namespace TelegramBot;

/// <summary>A text message from a user.</summary>
public sealed class BotMessageReceived
{
    public required long ChatId { get; init; }
    public required string Text { get; init; }
}

/// <summary>An inline-button press. <see cref="Command"/> is the button's callback data.</summary>
public sealed class ButtonPressed
{
    public required long ChatId { get; init; }
    public required string Command { get; init; }
}

/// <summary>Produced by the scheduler when the user takes too long.</summary>
public sealed class FeedbackTimeout
{
    public required long ChatId { get; init; }
}

public sealed class MessageAwaiter : IEventAwaiter<BotMessageReceived>
{
    public MessageAwaiter(long chatId) => AwaiterId = $"message-{chatId}";

    public MessageAwaiter(BotMessageReceived @event) => AwaiterId = $"message-{@event.ChatId}";

    public string AwaiterId { get; }
}

public sealed class ButtonAwaiter : IEventAwaiter<ButtonPressed>
{
    public ButtonAwaiter(long chatId) => AwaiterId = $"button-{chatId}";

    public ButtonAwaiter(ButtonPressed @event) => AwaiterId = $"button-{@event.ChatId}";

    public string AwaiterId { get; }
}

public sealed class FeedbackTimeoutAwaiter : IEventAwaiter<FeedbackTimeout>
{
    public FeedbackTimeoutAwaiter(long chatId) => AwaiterId = $"timeout-{chatId}";

    public FeedbackTimeoutAwaiter(FeedbackTimeout @event) => AwaiterId = $"timeout-{@event.ChatId}";

    public string AwaiterId { get; }
}
