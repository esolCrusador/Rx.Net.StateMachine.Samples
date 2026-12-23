using Rx.Net.StateMachine.Events;

namespace UserRegistrationDialog;

/// <summary>A chat message from a user. Routed to sessions by <see cref="MessageAwaiter"/>.</summary>
public sealed class BotMessageReceived
{
    public required long ChatId { get; init; }
    public required string Text { get; init; }
}

/// <summary>An inline-button press. Routed to sessions by <see cref="ButtonAwaiter"/>.</summary>
public sealed class ButtonPressed
{
    public required long ChatId { get; init; }
    public required string Command { get; init; }
}

/// <summary>Produced by a scheduler when registration takes too long.</summary>
public sealed class RegistrationTimeout
{
    public required long ChatId { get; init; }
}

/// <summary>
/// Awaiter for chat messages of one chat. The id is derived from the chat id, so
/// <c>HandleEvent</c> finds exactly the sessions of that chat waiting for a message —
/// the database lookup is by this identifier, not by scanning sessions.
/// </summary>
public sealed class MessageAwaiter : IEventAwaiter<BotMessageReceived>
{
    public long ChatId { get; }
    public string AwaiterId => $"message-{ChatId}";

    public MessageAwaiter(long chatId) => ChatId = chatId;

    public MessageAwaiter(BotMessageReceived @event) : this(@event.ChatId)
    {
    }
}

public sealed class ButtonAwaiter : IEventAwaiter<ButtonPressed>
{
    public long ChatId { get; }
    public string AwaiterId => $"button-{ChatId}";

    public ButtonAwaiter(long chatId) => ChatId = chatId;

    public ButtonAwaiter(ButtonPressed @event) : this(@event.ChatId)
    {
    }
}

public sealed class RegistrationTimeoutAwaiter : IEventAwaiter<RegistrationTimeout>
{
    public long ChatId { get; }
    public string AwaiterId => $"registration-timeout-{ChatId}";

    public RegistrationTimeoutAwaiter(long chatId) => ChatId = chatId;

    public RegistrationTimeoutAwaiter(RegistrationTimeout @event) : this(@event.ChatId)
    {
    }
}
