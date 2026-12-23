using Rx.Net.StateMachine.Events;

namespace TestingWorkflows;

/// <summary>A text answer from a participant.</summary>
public sealed class MessageReceived
{
    public required long ParticipantId { get; init; }
    public required string Text { get; init; }
}

/// <summary>Produced by the scheduler when the participant takes too long.</summary>
public sealed class SurveyTimeout
{
    public required long ParticipantId { get; init; }
}

public sealed class MessageAwaiter : IEventAwaiter<MessageReceived>
{
    public MessageAwaiter(long participantId) => AwaiterId = $"message-{participantId}";

    public MessageAwaiter(MessageReceived @event) => AwaiterId = $"message-{@event.ParticipantId}";

    public string AwaiterId { get; }
}

public sealed class SurveyTimeoutAwaiter : IEventAwaiter<SurveyTimeout>
{
    public SurveyTimeoutAwaiter(long participantId) => AwaiterId = $"timeout-{participantId}";

    public SurveyTimeoutAwaiter(SurveyTimeout @event) => AwaiterId = $"timeout-{@event.ParticipantId}";

    public string AwaiterId { get; }
}
