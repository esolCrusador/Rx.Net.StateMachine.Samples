using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Rx.Net.StateMachine.EntityFramework;
using Rx.Net.StateMachine.Persistance;
using System.Text.Json;

namespace ParallelAndLoops;

public static class ReportBootstrapper
{
    public static IServiceCollection AddReportPipeline(
        this IServiceCollection services,
        Func<IServiceProvider, DbContextOptions<ReportDbContext>> createOptions,
        ISimpleScheduler? scheduler = null,
        FakePublisher? publisher = null,
        INotifier? notifier = null)
    {
        services.TryAddSingleton(new JsonSerializerOptions());
        services.AddSingleton(scheduler ?? new RealSimpleScheduler());
        services.AddSingleton(publisher ?? new FakePublisher());
        services.AddSingleton(notifier ?? new ConsoleNotifier(Console.Out));
        services.AddSingleton<ApprovalControl>();
        services.AddSingleton<ReportDispatcher>();

        return services
            .AddEFStateMachine()
            .WithContext<ReportContext>()
            .WithKey(ctx => ctx.ReportId)
            .AddAwaiterHandler<SourceReady>(b => b.WithAwaiter<SourceReadyAwaiter>())
            .AddAwaiterHandler<ApprovalDecided>(b => b.WithAwaiter<ApprovalAwaiter>())
            .AddAwaiterHandler<DelayElapsed>(b => b.WithAwaiter<DelayElapsedAwaiter>())
            .WithDbContext(sp => new ReportDbContext(createOptions(sp)))
            .WithDefaultUnitOfWork()
            .AddStateMachine<ReportContext>()
            .AddWorkflows(typeof(ReportBootstrapper).Assembly);
    }

    public static IServiceCollection AddReportPipeline(
        this IServiceCollection services,
        string connectionString,
        ISimpleScheduler? scheduler = null,
        FakePublisher? publisher = null,
        INotifier? notifier = null)
    {
        return services.AddReportPipeline(
            _ => new DbContextOptionsBuilder<ReportDbContext>().UseNpgsql(connectionString).Options,
            scheduler, publisher, notifier);
    }

    /// <summary>Adapter: produced/delivered objects → typed <c>HandleEvent</c> calls.</summary>
    public sealed class ReportDispatcher(ISimpleScheduler scheduler, WorkflowManager<ReportContext> workflowManager)
    {
        public void Wire()
        {
            switch (scheduler)
            {
                case RealSimpleScheduler real:
                    real.Handler = DispatchAsync;
                    break;
                case ManualSimpleScheduler manual:
                    manual.Handler = DispatchAsync;
                    break;
            }
        }

        public async Task DispatchAsync(object @event)
        {
            switch (@event)
            {
                case SourceReady ready:
                    await workflowManager.HandleEvent(ready, null, CancellationToken.None);
                    break;
                case ApprovalDecided decided:
                    await workflowManager.HandleEvent(decided, null, CancellationToken.None);
                    break;
                case DelayElapsed elapsed:
                    await workflowManager.HandleEvent(elapsed, null, CancellationToken.None);
                    break;
                default:
                    throw new NotSupportedException($"Unknown report event {@event.GetType().Name}");
            }
        }
    }
}
