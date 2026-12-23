using Rx.Net.StateMachine.Events;
using Rx.Net.StateMachine.Flow;
using Rx.Net.StateMachine.WorkflowFactories;

namespace HelloWorkflow;

/// <summary>The event the workflow waits for ("user pressed Continue").</summary>
public sealed class ContinuePressed
{
}

/// <summary>
/// Tells the state machine which sessions this event belongs to.
/// The <see cref="AwaiterId"/> must match what <see cref="ContinueAwaiter"/> registered
/// via <c>StopAndWait(...).For(...)</c> — in the EF-backed samples this id is indexed
/// in the database and routes the event to exactly the waiting sessions.
/// </summary>
public sealed class ContinueAwaiter : IEventAwaiter<ContinuePressed>
{
    public string AwaiterId => "continue-pressed";

    public ContinueAwaiter()
    {
    }

    public ContinueAwaiter(ContinuePressed _)
    {
    }
}

/// <summary>
/// The smallest useful workflow: greet (and <c>Persist</c> that step), wait for an
/// external event, then finish. Because the "Greeted" step is persisted, resuming
/// from a serialized state string later does not repeat the greeting.
/// </summary>
public sealed class GreetingWorkflow(TextWriter output) : Workflow<string>
{
    public override string WorkflowId => "GreetingWorkflow-v1";

    public override IFlow<string?> Execute(IFlow<string> flow)
    {
        return flow
            .SelectAsync(async name =>
            {
                await output.WriteLineAsync($"Hello, {name}!");
                return name;
            })
            .Persist("Greeted")
            .StopAndWait().For<ContinuePressed>("Continue", _ => new ContinueAwaiter())
            // After StopAndWait the flow carries the EVENT, not the name.
            // The persisted "Greeted" step is how completed steps hand data back on resume.
            .SelectAsync(async (_, scope) =>
            {
                var name = scope.TryGetStep<string>("Greeted", out var greeted)
                    ? greeted
                    : throw new InvalidOperationException("Greeted step was not persisted.");
                await output.WriteLineAsync($"Welcome aboard, {name}. Your profile is being created...");
                return (string?)$"{name} was greeted";
            });
    }
}
