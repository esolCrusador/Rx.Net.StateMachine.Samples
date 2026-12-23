using Rx.Net.StateMachine.Flow;
using Rx.Net.StateMachine.WorkflowFactories;

namespace TelegramBot;

public sealed class FeedbackParameters
{
    public required long ChatId { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);
}

/// <summary>Carried through the comment/timeout race (persisted as the
/// "RatingGiven" step; inside WhenAny threads data travels by closure).</summary>
public sealed class FeedbackState
{
    public required long ChatId { get; init; }
    public required int Rating { get; init; }
    public TimeSpan Timeout { get; init; }
}

/// <summary>
/// Two-step feedback dialog: rate with buttons → optional comment → done.
/// The comment step races a scheduler timeout, exactly like sample 03 —
/// the workflow is transport-agnostic; Telegram only enters through
/// <see cref="IChatService"/> and the event producers.
/// </summary>
public sealed class FeedbackWorkflow(
    IChatService chat,
    IScheduleService scheduler) : Workflow<FeedbackParameters>
{
    public const string Id = "FeedbackWorkflow-v1";

    public override string WorkflowId => Id;

    public override IFlow<string?> Execute(IFlow<FeedbackParameters> flow)
    {
        // Send-once guards: on resume, operators between persisted steps
        // re-execute, so sends check their checkpoint step first.
        return flow
            .Persist("Initialized")
            .SelectAsync(async (parameters, scope) =>
            {
                if (!scope.TryGetStep<FeedbackParameters>("AskedRating", out _))
                {
                    await chat.SendButtonsAsync(parameters.ChatId, "How was your experience?",
                        new[]
                        {
                            ("rate1", "1"), ("rate2", "2"), ("rate3", "3"), ("rate4", "4"), ("rate5", "5"),
                        });
                }
                return parameters;
            })
            .Persist("AskedRating")
            .Select((parameters, scope) => scope.StopAndWait<ButtonPressed>(
                "RatingButton",
                new ButtonAwaiter(parameters.ChatId),
                button => button.Command.StartsWith("rate", StringComparison.Ordinal)))
            .SelectAsync(async (button, scope) =>
            {
                var parameters = scope.TryGetStep<FeedbackParameters>("Initialized", out var stored)
                    ? stored
                    : throw new InvalidOperationException("Initialized step was not persisted.");
                var rating = int.Parse(button.Command["rate".Length..]);

                if (!scope.TryGetStep<FeedbackState>("RatingGiven", out _))
                {
                    await chat.SendAsync(parameters.ChatId, "Thanks! Add a comment, or send /skip.");
                }

                return new FeedbackState
                {
                    ChatId = parameters.ChatId,
                    Rating = rating,
                    Timeout = parameters.Timeout,
                };
            })
            .Persist("RatingGiven")
            .WhenAny("comment",
                flow => flow
                    .Select((state, scope) => scope.StopAndWait<BotMessageReceived>(
                        "CommentMessage",
                        new MessageAwaiter(state.ChatId),
                        message => !string.IsNullOrWhiteSpace(message.Text))
                        .SelectAsync(async message =>
                        {
                            await chat.SendAsync(state.ChatId, "Feedback saved. Thank you!");
                            var text = message.Text == "/skip" ? "skipped" : message.Text;
                            return (string?)$"feedback:{state.Rating}:{text}";
                        })),
                flow => flow
                    .SelectAsync(async (state, scope) =>
                    {
                        if (!scope.TryGetStep<FeedbackState>("TimeoutScheduled", out _))
                        {
                            await scheduler.ScheduleAsync(new FeedbackTimeout { ChatId = state.ChatId }, state.Timeout);
                        }
                        return state;
                    })
                    .Persist("TimeoutScheduled")
                    .Select((state, scope) => scope.StopAndWait<FeedbackTimeout>(
                        "FeedbackTimeout",
                        new FeedbackTimeoutAwaiter(state.ChatId))
                        .SelectAsync(async _ =>
                        {
                            await chat.SendAsync(state.ChatId, "Feedback timed out.");
                            return (string?)"timeout";
                        })));
    }
}
