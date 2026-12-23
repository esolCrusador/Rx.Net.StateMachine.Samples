using Rx.Net.StateMachine.Events;

namespace ParallelAndLoops;

/// <summary>A data source finished preparing its slice of the report.</summary>
public sealed class SourceReady
{
    public required string SourceName { get; init; }
}

/// <summary>Approver answered the approval request.</summary>
public sealed class ApprovalDecided
{
    public required int ReportId { get; init; }
    public bool Approved { get; init; }
}

/// <summary>Retry-delay timer fired (produced by the scheduler).</summary>
public sealed class DelayElapsed
{
    public required int ReportId { get; init; }
}

/// <summary>Awaiter id embeds the source name: one waiting branch per source.</summary>
public sealed class SourceReadyAwaiter : IEventAwaiter<SourceReady>
{
    public SourceReadyAwaiter(string sourceName) => AwaiterId = $"source-ready-{sourceName}";

    public SourceReadyAwaiter(SourceReady @event) => AwaiterId = $"source-ready-{@event.SourceName}";

    public string AwaiterId { get; }
}

public sealed class ApprovalAwaiter : IEventAwaiter<ApprovalDecided>
{
    public ApprovalAwaiter(int reportId) => AwaiterId = $"approval-{reportId}";

    public ApprovalAwaiter(ApprovalDecided @event) => AwaiterId = $"approval-{@event.ReportId}";

    public string AwaiterId { get; }
}

/// <summary>Reused across loop iterations — the loop scope (recursion depth) separates them.</summary>
public sealed class DelayElapsedAwaiter : IEventAwaiter<DelayElapsed>
{
    public DelayElapsedAwaiter(int reportId) => AwaiterId = $"retry-delay-{reportId}";

    public DelayElapsedAwaiter(DelayElapsed @event) => AwaiterId = $"retry-delay-{@event.ReportId}";

    public string AwaiterId { get; }
}
