using Rx.Net.StateMachine.Flow;
using Rx.Net.StateMachine.WorkflowFactories;

namespace UserRegistrationDialog;

public sealed class RegistrationParameters
{
    public required long ChatId { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>Carried through the confirm/timeout race. Persisted as a step value,
/// so both <c>WhenAny</c> threads (and resumes) can read it without scope-prefix tricks.</summary>
public sealed class RegistrationState
{
    public required long ChatId { get; init; }
    public required string Name { get; init; }
    public TimeSpan Timeout { get; init; }
}

/// <summary>
/// Multi-step chat registration:
/// ask for a name → await the user's message → ask to confirm with a button
/// (other buttons are ignored via a <c>matches</c> predicate) → welcome,
/// racing a scheduler-produced timeout the whole time.
/// </summary>
public sealed class RegistrationWorkflow(
    IChatService chat,
    IScheduleService scheduler) : Workflow<RegistrationParameters>
{
    public const string Id = "RegistrationWorkflow-v1";

    public override string WorkflowId => Id;

    public override IFlow<string?> Execute(IFlow<RegistrationParameters> flow)
    {
        // NOTE on replay: when a persisted session resumes, the flow re-executes
        // operators between persisted steps. Side-effecting steps therefore guard
        // on their checkpoint step ("send once" = the Persist right after it).
        return flow
            .Persist("Initialized")
            .SelectAsync(async (parameters, scope) =>
            {
                if (!scope.TryGetStep<RegistrationParameters>("AskedForName", out _))
                {
                    await chat.SendAsync(parameters.ChatId, "Hello! Please enter your name:");
                }
                return parameters;
            })
            .Persist("AskedForName")
            .Select((parameters, scope) => scope.StopAndWait<BotMessageReceived>(
                "NameMessage",
                new MessageAwaiter(parameters.ChatId),
                message => !string.IsNullOrWhiteSpace(message.Text)))
            .SelectAsync(async (message, scope) =>
            {
                var parameters = scope.TryGetStep<RegistrationParameters>("Initialized", out var stored)
                    ? stored
                    : throw new InvalidOperationException("Initialized step was not persisted.");
                if (!scope.TryGetStep<RegistrationState>("NameGiven", out _))
                {
                    await chat.SendButtonsAsync(message.ChatId, $"Your name is \"{message.Text}\". Confirm?",
                        new[] { ("confirm", "Yes, that's me"), ("restart", "Oops, wrong name") });
                }
                return new RegistrationState
                {
                    ChatId = message.ChatId,
                    Name = message.Text,
                    Timeout = parameters.Timeout,
                };
            })
            .Persist("NameGiven")
            // Inside WhenAny threads the scope is prefixed ("confirm.…"), so data from
            // outer steps is carried by closure over the flow element — the same
            // pattern Wisk's ModuleScenarioWorkflow uses for its cancel branch.
            // On resume the element is re-emitted from the persisted "NameGiven" step,
            // so the closure is rebuilt with the right state.
            .WhenAny("confirm",
                flow => flow
                    .Select((state, scope) => scope.StopAndWait<ButtonPressed>(
                        "ConfirmButton",
                        new ButtonAwaiter(state.ChatId),
                        button => button.Command == "confirm")
                        .SelectAsync(async _ =>
                        {
                            await chat.SendAsync(state.ChatId, $"Welcome, {state.Name}!");
                            return (string?)$"registered:{state.Name}";
                        })),
                flow => flow
                    .SelectAsync(async (state, scope) =>
                    {
                        // Guarded by the Persist below so a replay does not schedule twice.
                        if (!scope.TryGetStep<RegistrationState>("TimeoutScheduled", out _))
                        {
                            await scheduler.ScheduleAsync(new RegistrationTimeout { ChatId = state.ChatId }, state.Timeout);
                        }
                        return state;
                    })
                    .Persist("TimeoutScheduled")
                    .Select((state, scope) => scope.StopAndWait<RegistrationTimeout>(
                        "RegistrationTimeout",
                        new RegistrationTimeoutAwaiter(state.ChatId))
                        .SelectAsync(async _ =>
                        {
                            await chat.SendAsync(state.ChatId, "Registration timed out. Send /start to try again.");
                            return (string?)"timeout";
                        })));
    }
}
