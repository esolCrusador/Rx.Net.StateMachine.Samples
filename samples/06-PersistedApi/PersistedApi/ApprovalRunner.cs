using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rx.Net.StateMachine.Persistance;
using Rx.Net.StateMachine.States;

namespace PersistedApi;

/// <summary>Workflow operations shared by the HTTP handlers (and reusable from any host).</summary>
public static class ApprovalRunner
{
    /// <summary>Sessions FK to the context row — seed the request once (idempotent).</summary>
    public static async Task EnsureRequestAsync(
        DbContextOptions<ApprovalDbContext> options,
        ApprovalParameters parameters,
        CancellationToken cancellationToken = default)
    {
        await using var db = new ApprovalDbContext(options);
        if (await db.Set<ApprovalContext>().FindAsync(new object[] { parameters.RequestId }, cancellationToken) is null)
        {
            db.Add(new ApprovalContext
            {
                RequestId = parameters.RequestId,
                Title = parameters.Title,
                Amount = parameters.Amount,
            });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public static async Task<Guid> StartAsync(
        IServiceProvider services,
        ApprovalParameters parameters,
        CancellationToken cancellationToken = default)
    {
        services.GetRequiredService<ApprovalBootstrapper.ApprovalDispatcher>().Wire();

        var workflowManager = services.GetRequiredService<WorkflowManager<ApprovalContext>>();
        var context = new ApprovalContext
        {
            RequestId = parameters.RequestId,
            Title = parameters.Title,
            Amount = parameters.Amount,
        };

        var handling = await workflowManager
            .Start<ApprovalParameters>(context, parameters)
            .Workflow<ApprovalWorkflow>(cancellationToken);

        return handling.SessionId
            ?? throw new InvalidOperationException("Workflow start did not return a session id.");
    }

    public static Task DecideAsync(
        IServiceProvider services,
        ApprovalDecided decision,
        CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<ApprovalContext>>();
        return workflowManager.HandleEvent(decision, null, cancellationToken);
    }

    public static Task<SessionStateStatus?> GetStatusAsync(
        IServiceProvider services,
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<ApprovalContext>>();
        return workflowManager.GetStatus(sessionId, cancellationToken);
    }

    public static Task<string?> WaitForResultAsync(
        IServiceProvider services,
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<ApprovalContext>>();
        return workflowManager.GetResult(sessionId, cancellationToken);
    }
}
