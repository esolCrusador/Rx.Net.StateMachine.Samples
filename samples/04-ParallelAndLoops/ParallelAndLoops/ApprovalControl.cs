using Rx.Net.StateMachine;
using Rx.Net.StateMachine.Flow;

namespace ParallelAndLoops;

/// <summary>
/// A reusable sub-flow ("control") — the lib's composition unit for nested
/// behavior, the same role <c>RequestCommentControl</c> plays in Wisk and in
/// the lib's own tests. The caller passes a child scope
/// (<c>scope.BeginScope("approval")</c>), so every step/event-state inside is
/// namespaced under that scope and can never collide with the parent flow.
/// </summary>
public sealed class ApprovalControl(INotifier notifier)
{
    /// <summary>Asks for approval and parks until <see cref="ApprovalDecided"/> arrives.</summary>
    public IFlow<bool> RequestApproval(StateMachineScope scope, int reportId)
    {
        return scope.StartFlow(reportId)
            .SelectAsync(async (id, _) =>
            {
                await notifier.SendAsync($"Please approve report {id} (approve / reject).");
                return id;
            })
            .Persist("ApprovalRequested")
            .StopAndWait().For<ApprovalDecided>("Decision", _ => new ApprovalAwaiter(reportId))
            .Select(decision => decision.Approved);
    }
}
