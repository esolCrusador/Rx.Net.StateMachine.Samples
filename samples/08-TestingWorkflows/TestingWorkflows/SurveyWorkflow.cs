using Rx.Net.StateMachine.Flow;
using Rx.Net.StateMachine.WorkflowFactories;

namespace TestingWorkflows;

public sealed class SurveyParameters
{
    public required long ParticipantId { get; init; }
    public required string Question { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>
/// The workflow under test in this sample: ask one question, wait for a
/// non-empty answer, race a timeout. Deliberately small — the sample is
/// about the test harness around it, not the dialog (see samples 03/05).
/// </summary>
public sealed class SurveyWorkflow(
    IChatService chat,
    IScheduleService scheduler) : Workflow<SurveyParameters>
{
    public const string Id = "SurveyWorkflow-v1";

    public override string WorkflowId => Id;

    public override IFlow<string?> Execute(IFlow<SurveyParameters> flow)
    {
        return flow
            .Persist("Initialized")
            .SelectAsync(async (parameters, scope) =>
            {
                // Send-once guard (replay-safe side effect, see sample 03).
                if (!scope.TryGetStep<SurveyParameters>("AskedQuestion", out _))
                {
                    await chat.SendAsync(parameters.ParticipantId, parameters.Question);
                }
                return parameters;
            })
            .Persist("AskedQuestion")
            .WhenAny("answer",
                flow => flow
                    .Select((parameters, scope) => scope.StopAndWait<MessageReceived>(
                        "AnswerMessage",
                        new MessageAwaiter(parameters.ParticipantId),
                        message => !string.IsNullOrWhiteSpace(message.Text))
                        .SelectAsync(async message =>
                        {
                            await chat.SendAsync(parameters.ParticipantId, "Thanks!");
                            return (string?)$"answer:{message.Text}";
                        })),
                flow => flow
                    .SelectAsync(async (parameters, scope) =>
                    {
                        if (!scope.TryGetStep<SurveyParameters>("TimeoutScheduled", out _))
                        {
                            await scheduler.ScheduleAsync(
                                new SurveyTimeout { ParticipantId = parameters.ParticipantId },
                                parameters.Timeout);
                        }
                        return parameters;
                    })
                    .Persist("TimeoutScheduled")
                    .Select((parameters, scope) => scope.StopAndWait<SurveyTimeout>(
                        "SurveyTimeout",
                        new SurveyTimeoutAwaiter(parameters.ParticipantId))
                        .SelectAsync(async _ =>
                        {
                            await chat.SendAsync(parameters.ParticipantId, "Survey timed out.");
                            return (string?)"timeout";
                        })));
    }
}
