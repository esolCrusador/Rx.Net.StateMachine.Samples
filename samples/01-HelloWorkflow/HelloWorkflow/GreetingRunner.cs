using Microsoft.Extensions.Logging.Abstractions;
using Rx.Net.StateMachine;
using Rx.Net.StateMachine.Exceptions;
using Rx.Net.StateMachine.Storage;
using Rx.Net.StateMachine.States;

namespace HelloWorkflow;

public sealed record GreetingResult(string FirstStatus, string StateString, string FinalStatus, string? FinalResult);

/// <summary>
/// Runs the greeting workflow with non-persistent storage, then resumes it from the
/// serialized minimal state string — the same string an EF-backed sample would reload
/// from the database on a later request. No DI container, no database: <see cref="StateMachine"/>
/// used directly, which is all sample 01 needs to teach <c>IFlow</c>/<c>Persist</c>.
/// </summary>
public static class GreetingRunner
{
    public static async Task<GreetingResult> RunAsync(string name, TextWriter output, CancellationToken cancellationToken = default)
    {
        var stateMachine = new StateMachine(
            new WorkflowFatalExceptions(Array.Empty<WorkflowFatalExceptionRegistration>()),
            NullLogger<StateMachine>.Instance);

        SessionState? captured = null;
        var storage = SessionStateStorage.NonePersistent(state =>
        {
            captured = state;
            return Task.CompletedTask;
        });

        var workflow = new GreetingWorkflow(output);

        // Phase 1: run until the workflow waits for ContinuePressed.
        var first = await stateMachine.StartHandleWorkflow(name, "console", null, storage, workflow, cancellationToken);
        if (captured == null)
            throw new InvalidOperationException("Workflow did not persist any state.");

        // Serialize the session the way the non-persistent callback-query path does it.
        var stateString = new StateMachineScope(stateMachine, captured, storage, cancellationToken).GetStateString();

        // Phase 2: reload from the string (as if in a new process) and deliver the event.
        var resumedState = stateMachine.ParseSessionState("console", stateString);
        stateMachine.ForceAddEvent(resumedState, new ContinuePressed());
        var final = await stateMachine.HandleWorkflow(resumedState, storage, workflow, cancellationToken);

        return new GreetingResult(first.Status.ToString(), stateString, final.Status.ToString(), final.Result);
    }
}
