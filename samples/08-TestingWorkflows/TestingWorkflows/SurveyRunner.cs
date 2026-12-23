using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rx.Net.StateMachine.Persistance;

namespace TestingWorkflows;

/// <summary>Host operations under test: start, answer, wait for the result.</summary>
public static class SurveyRunner
{
    /// <summary>Sessions FK to the context row — seed the participant once (idempotent).</summary>
    public static async Task EnsureParticipantAsync(DbContextOptions<SurveyDbContext> options, long participantId, CancellationToken cancellationToken = default)
    {
        await using var db = new SurveyDbContext(options);
        if (await db.Set<SurveyContext>().FindAsync(new object[] { participantId }, cancellationToken) is null)
        {
            db.Add(new SurveyContext { ParticipantId = participantId });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public static async Task<Guid> StartAsync(IServiceProvider services, SurveyParameters parameters, CancellationToken cancellationToken = default)
    {
        services.GetRequiredService<SurveyBootstrapper.SurveyDispatcher>().Wire();

        var workflowManager = services.GetRequiredService<WorkflowManager<SurveyContext>>();
        var context = new SurveyContext { ParticipantId = parameters.ParticipantId };
        var handling = await workflowManager
            .Start<SurveyParameters>(context, parameters)
            .Workflow<SurveyWorkflow>(cancellationToken);

        return handling.SessionId
            ?? throw new InvalidOperationException("Workflow start did not return a session id.");
    }

    public static Task SendMessageAsync(IServiceProvider services, long participantId, string text, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<SurveyContext>>();
        return workflowManager.HandleEvent(new MessageReceived { ParticipantId = participantId, Text = text }, null, cancellationToken);
    }

    public static Task<string?> WaitForResultAsync(IServiceProvider services, Guid sessionId, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<SurveyContext>>();
        return workflowManager.GetResult(sessionId, cancellationToken);
    }
}
