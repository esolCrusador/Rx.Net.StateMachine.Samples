using Rx.Net.StateMachine.Flow;
using Rx.Net.StateMachine.WorkflowFactories;

namespace PersistedApi;

public sealed class ApprovalParameters
{
    public required long RequestId { get; init; }
    public required string Title { get; init; }
    public decimal Amount { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>
/// Waits for an approver's decision, racing a scheduler timeout.
/// Decisions arrive as HTTP calls (see Program.cs) and become
/// <see cref="ApprovalDecided"/> events — the workflow stays transport-free.
/// </summary>
public sealed class ApprovalWorkflow(
    INotificationService notifications,
    IScheduleService scheduler) : Workflow<ApprovalParameters>
{
    public const string Id = "ApprovalWorkflow-v1";

    public override string WorkflowId => Id;

    public override IFlow<string?> Execute(IFlow<ApprovalParameters> flow)
    {
        return flow
            .Persist("Initialized")
            .SelectAsync(async (parameters, scope) =>
            {
                // Send-once guard: resumes replay operators between persists.
                if (!scope.TryGetStep<ApprovalParameters>("Notified", out _))
                {
                    await notifications.NotifyDecisionNeededAsync(parameters);
                }
                return parameters;
            })
            .Persist("Notified")
            .WhenAny("decision",
                flow => flow
                    .Select((parameters, scope) => scope.StopAndWait<ApprovalDecided>(
                        "Decision",
                        new ApprovalAwaiter(parameters.RequestId))
                        .Select(decision => (string?)(decision.Approved
                            ? $"approved:{parameters.RequestId}"
                            : $"rejected:{parameters.RequestId}:{decision.Reason ?? "no reason"}"))),
                flow => flow
                    .SelectAsync(async (parameters, scope) =>
                    {
                        if (!scope.TryGetStep<ApprovalParameters>("TimeoutScheduled", out _))
                        {
                            await scheduler.ScheduleAsync(
                                new ApprovalTimeout { RequestId = parameters.RequestId },
                                parameters.Timeout);
                        }
                        return parameters;
                    })
                    .Persist("TimeoutScheduled")
                    .Select((parameters, scope) => scope.StopAndWait<ApprovalTimeout>(
                        "ApprovalTimeout",
                        new ApprovalTimeoutAwaiter(parameters.RequestId))
                        .Select(_ => (string?)$"timeout:{parameters.RequestId}")));
    }
}
