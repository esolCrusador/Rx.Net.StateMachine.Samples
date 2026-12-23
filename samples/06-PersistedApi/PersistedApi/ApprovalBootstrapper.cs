using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Rx.Net.StateMachine.EntityFramework;
using Rx.Net.StateMachine.Persistance;
using System.Text.Json;

namespace PersistedApi;

public static class ApprovalBootstrapper
{
    public static IServiceCollection AddApprovalWorkflow(
        this IServiceCollection services,
        Func<IServiceProvider, DbContextOptions<ApprovalDbContext>> createOptions,
        IScheduleService? scheduler = null,
        INotificationService? notifications = null)
    {
        services.TryAddSingleton(new JsonSerializerOptions());
        services.AddSingleton(scheduler ?? new RealScheduleService());
        if (notifications is not null)
        {
            services.AddSingleton(notifications);
        }
        else
        {
            services.AddSingleton<INotificationService, ConsoleNotificationService>();
        }
        services.AddSingleton<ApprovalDispatcher>();

        return services
            .AddEFStateMachine()
            .WithContext<ApprovalContext>()
            .WithKey(ctx => ctx.RequestId)
            .AddAwaiterHandler<ApprovalDecided>(b => b.WithAwaiter<ApprovalAwaiter>())
            .AddAwaiterHandler<ApprovalTimeout>(b => b.WithAwaiter<ApprovalTimeoutAwaiter>())
            .WithDbContext(sp => new ApprovalDbContext(createOptions(sp)))
            .WithDefaultUnitOfWork()
            .AddStateMachine<ApprovalContext>()
            .AddWorkflows(typeof(ApprovalBootstrapper).Assembly);
    }

    /// <summary>Adapter: scheduler-produced objects → typed <c>HandleEvent</c> calls.</summary>
    public sealed class ApprovalDispatcher(IScheduleService scheduler, WorkflowManager<ApprovalContext> workflowManager)
    {
        public void Wire()
        {
            switch (scheduler)
            {
                case RealScheduleService real:
                    real.Handler = DispatchAsync;
                    break;
                case ManualScheduleService manual:
                    manual.Handler = DispatchAsync;
                    break;
            }
        }

        public async Task DispatchAsync(object @event)
        {
            switch (@event)
            {
                case ApprovalTimeout timeout:
                    await workflowManager.HandleEvent(timeout, null, CancellationToken.None);
                    break;
                default:
                    throw new NotSupportedException($"Unknown approval event {@event.GetType().Name}");
            }
        }
    }
}
