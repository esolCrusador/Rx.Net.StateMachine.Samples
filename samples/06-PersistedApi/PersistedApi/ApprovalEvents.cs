using Rx.Net.StateMachine.Events;

namespace PersistedApi;

/// <summary>An approver decided on a request.</summary>
public sealed class ApprovalDecided
{
    public required long RequestId { get; init; }
    public bool Approved { get; init; }
    public string? Reason { get; init; }
}

/// <summary>Produced by the scheduler when nobody decides in time.</summary>
public sealed class ApprovalTimeout
{
    public required long RequestId { get; init; }
}

public sealed class ApprovalAwaiter : IEventAwaiter<ApprovalDecided>
{
    public ApprovalAwaiter(long requestId) => AwaiterId = $"approval-{requestId}";

    public ApprovalAwaiter(ApprovalDecided @event) => AwaiterId = $"approval-{@event.RequestId}";

    public string AwaiterId { get; }
}

public sealed class ApprovalTimeoutAwaiter : IEventAwaiter<ApprovalTimeout>
{
    public ApprovalTimeoutAwaiter(long requestId) => AwaiterId = $"approval-timeout-{requestId}";

    public ApprovalTimeoutAwaiter(ApprovalTimeout @event) => AwaiterId = $"approval-timeout-{@event.RequestId}";

    public string AwaiterId { get; }
}
