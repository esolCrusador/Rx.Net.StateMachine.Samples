using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Rx.Net.StateMachine.EntityFramework;
using Rx.Net.StateMachine.Persistance;
using System.Text.Json;

namespace TestingWorkflows;

public static class SurveyBootstrapper
{
    public static IServiceCollection AddSurvey(
        this IServiceCollection services,
        Func<IServiceProvider, DbContextOptions<SurveyDbContext>> createOptions,
        IScheduleService? scheduler = null,
        IChatService? chat = null)
    {
        services.TryAddSingleton(new JsonSerializerOptions());
        services.AddSingleton(chat ?? new ConsoleChatService(Console.Out));
        services.AddSingleton(scheduler ?? new RealScheduleService());
        services.AddSingleton<SurveyDispatcher>();

        return services
            .AddEFStateMachine()
            .WithContext<SurveyContext>()
            .WithKey(ctx => ctx.ParticipantId)
            .AddAwaiterHandler<MessageReceived>(b => b.WithAwaiter<MessageAwaiter>())
            .AddAwaiterHandler<SurveyTimeout>(b => b.WithAwaiter<SurveyTimeoutAwaiter>())
            .WithDbContext(sp => new SurveyDbContext(createOptions(sp)))
            .WithDefaultUnitOfWork()
            .AddStateMachine<SurveyContext>()
            .AddWorkflows(typeof(SurveyBootstrapper).Assembly);
    }

    public static IServiceCollection AddSurvey(this IServiceCollection services, string connectionString)
    {
        return services.AddSurvey(
            _ => new DbContextOptionsBuilder<SurveyDbContext>().UseNpgsql(connectionString).Options);
    }

    /// <summary>Adapter: scheduler-produced objects → typed <c>HandleEvent</c> calls.</summary>
    public sealed class SurveyDispatcher(IScheduleService scheduler, WorkflowManager<SurveyContext> workflowManager)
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
                case SurveyTimeout timeout:
                    await workflowManager.HandleEvent(timeout, null, CancellationToken.None);
                    break;
                default:
                    throw new NotSupportedException($"Unknown survey event {@event.GetType().Name}");
            }
        }
    }
}
