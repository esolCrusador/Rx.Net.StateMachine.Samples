using Rx.Net.StateMachine;
using Rx.Net.StateMachine.Flow;
using Rx.Net.StateMachine.WorkflowFactories;

namespace ParallelAndLoops;

public sealed class ReportParameters
{
    public required int ReportId { get; init; }
    public string[] Sources { get; init; } = ["crm", "billing", "warehouse"];
    public int MaxPublishAttempts { get; init; } = 3;
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>Carries the parameters past operators that replace the flow element
/// (persisted as the "Started" step so resumes can recover them).</summary>
public sealed class ReportRun
{
    public required ReportParameters Parameters { get; init; }
}

/// <summary>
/// Report pipeline combining the three composition primitives:
/// <list type="bullet">
/// <item><c>WhenAll</c> — wait for every data source (one scoped branch each, events in any order);</item>
/// <item>a nested control — approval, composed in a child scope via <see cref="ApprovalControl"/>;</item>
/// <item><c>Loop</c> — retry publishing with a scheduled delay until success or attempts exhausted.</item>
/// </list>
/// </summary>
public sealed class ReportWorkflow(
    FakePublisher publisher,
    ISimpleScheduler scheduler,
    INotifier notifier,
    ApprovalControl approvalControl) : Workflow<ReportParameters>
{
    public const string Id = "ReportWorkflow-v1";

    public override string WorkflowId => Id;

    public override IFlow<string?> Execute(IFlow<ReportParameters> flow)
    {
        return flow
            .Persist("Initialized")
            .Select(parameters => new ReportRun { Parameters = parameters })
            .Persist("Started")
            // Parallel branches: each source gets its own scope, so the "Ready"
            // step ids cannot collide; the awaiter id carries the source name.
            // IMPORTANT: persist each branch's result inside its branch. Without
            // the Persist, branch #1's completion is not recorded — when source
            // #2's event arrives and the flow replays, it cannot tell #1 finished.
            .WhenAll((run, scope) => run.Parameters.Sources.Select((source, index) =>
                scope.BeginScope($"source-{source}")
                    .StopAndWait<SourceReady>("Ready", new SourceReadyAwaiter(source))
                    .Select(_ => $"ready:{source}")
                    .Persist($"Ready#{index}")))
            .Persist("SourcesReady")
            // Nested sub-flow (approval) in a child scope.
            .Select((_, scope) =>
            {
                var run = scope.TryGetStep<ReportRun>("Started", out var stored)
                    ? stored
                    : throw new InvalidOperationException("Started step was not persisted.");
                return approvalControl
                    .RequestApproval(scope.BeginScope("approval"), run.Parameters.ReportId)
                    .Select(approved => (run, approved));
            })
            .Select((pair, scope) => pair.approved
                ? PublishLoop(pair.run, scope)
                : scope.StartFlow($"rejected:report {pair.run.Parameters.ReportId}"))
            .TapException(ex => Console.Error.WriteLine($"[workflow] error: {ex.Message}"))
            .FinallyAsync(async (executed, result, ex, _) =>
            {
                // FinallyAsync runs after every handling — including parks
                // (executed == false). Only log on real completion.
                if (executed)
                {
                    await notifier.SendAsync($"Report workflow finished: {result ?? ex?.Message ?? "no result"}");
                }
            });
    }

    /// <summary>Retry-with-delay loop: each iteration publishes once, then either exits
    /// (published / attempts exhausted) or parks on the scheduler's delay event.</summary>
    private IFlow<string?> PublishLoop(ReportRun run, StateMachineScope scope)
    {
        bool IsLast(PublishOutcome outcome)
            => outcome.Published || outcome.Attempt >= run.Parameters.MaxPublishAttempts;

        return scope.Loop("publish",
            iterationScope => iterationScope.StartFlow(run)
                .SelectAsync(async (r, sc) =>
                {
                    // Replay guard: "AttemptOutcome" persists right after the publish call,
                    // so a resume at this depth returns the stored outcome instead of republishing.
                    if (sc.TryGetStep<PublishOutcome>("AttemptOutcome", out var done))
                    {
                        return done;
                    }
                    return await publisher.TryPublishAsync(r.Parameters.ReportId);
                })
                .Persist("AttemptOutcome")
                .Select((outcome, sc) => IsLast(outcome)
                    ? sc.StartFlow(outcome)
                    : sc.StartFlow(outcome)
                        .SelectAsync(async (o, sc2) =>
                        {
                            if (!sc2.TryGetStep<PublishOutcome>("RetryScheduled", out _))
                            {
                                await scheduler.ScheduleAsync(
                                    new DelayElapsed { ReportId = run.Parameters.ReportId },
                                    run.Parameters.RetryDelay);
                            }
                            return o;
                        })
                        .Persist("RetryScheduled")
                        .Select((o, sc3) => sc3
                            .StopAndWait<DelayElapsed>("RetryDelay", new DelayElapsedAwaiter(run.Parameters.ReportId))
                            .Select(_ => o))),
            outcome => IsLast(outcome))
            .Select(outcome => outcome.Published
                ? $"published:report {run.Parameters.ReportId} after {outcome.Attempt} attempt(s)"
                : $"failed:publish exhausted after {outcome.Attempt} attempts");
    }
}
