using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rx.Net.StateMachine.Persistance;

namespace ParallelAndLoops;

/// <summary>How a host drives the report pipeline: start, then feed source/approval events.</summary>
public static class ReportRunner
{
    public static ReportContext ContextFor(int reportId, string title = "Quarterly report")
        => new() { ReportId = reportId, Title = title };

    /// <summary>Sessions FK to the context row — seed the report once (idempotent).</summary>
    public static async Task EnsureReportAsync(DbContextOptions<ReportDbContext> options, int reportId, CancellationToken cancellationToken = default)
    {
        await using var db = new ReportDbContext(options);
        if (await db.Set<ReportContext>().FindAsync(new object[] { reportId }, cancellationToken) is null)
        {
            db.Add(ContextFor(reportId));
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public static async Task<Guid> StartAsync(IServiceProvider services, ReportParameters parameters, CancellationToken cancellationToken = default)
    {
        services.GetRequiredService<ReportBootstrapper.ReportDispatcher>().Wire();

        var workflowManager = services.GetRequiredService<WorkflowManager<ReportContext>>();
        var handling = await workflowManager
            .Start<ReportParameters>(ContextFor(parameters.ReportId), parameters)
            .Workflow<ReportWorkflow>(cancellationToken);

        return handling.SessionId
            ?? throw new InvalidOperationException("Workflow start did not return a session id.");
    }

    public static Task SourceReadyAsync(IServiceProvider services, string sourceName, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<ReportContext>>();
        return workflowManager.HandleEvent(new SourceReady { SourceName = sourceName }, null, cancellationToken);
    }

    public static Task DecideAsync(IServiceProvider services, int reportId, bool approved, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<ReportContext>>();
        return workflowManager.HandleEvent(new ApprovalDecided { ReportId = reportId, Approved = approved }, null, cancellationToken);
    }

    public static Task<string?> WaitForResultAsync(IServiceProvider services, Guid sessionId, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<ReportContext>>();
        return workflowManager.GetResult(sessionId, cancellationToken);
    }
}
