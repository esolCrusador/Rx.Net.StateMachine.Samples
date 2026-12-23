using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Rx.Net.StateMachine.EntityFramework;
using Rx.Net.StateMachine.Persistance;
using System.Text.Json;

namespace TelegramBot;

public static class TelegramDialogBootstrapper
{
    public static IServiceCollection AddTelegramDialog(
        this IServiceCollection services,
        Func<IServiceProvider, DbContextOptions<TelegramDialogDbContext>> createOptions,
        IScheduleService? scheduler = null,
        IChatService? chat = null)
    {
        services.TryAddSingleton(new JsonSerializerOptions());
        services.AddSingleton(chat ?? new ConsoleChatService(Console.Out));
        services.AddSingleton(scheduler ?? new RealScheduleService());
        services.AddSingleton<TelegramDialogDispatcher>();

        return services
            .AddEFStateMachine()
            .WithContext<TelegramUserContext>()
            .WithKey(ctx => ctx.ChatId)
            .AddAwaiterHandler<BotMessageReceived>(b => b.WithAwaiter<MessageAwaiter>())
            .AddAwaiterHandler<ButtonPressed>(b => b.WithAwaiter<ButtonAwaiter>())
            .AddAwaiterHandler<FeedbackTimeout>(b => b.WithAwaiter<FeedbackTimeoutAwaiter>())
            .WithDbContext(sp => new TelegramDialogDbContext(createOptions(sp)))
            .WithDefaultUnitOfWork()
            .AddStateMachine<TelegramUserContext>()
            .AddWorkflows(typeof(TelegramDialogBootstrapper).Assembly);
    }

    public static IServiceCollection AddTelegramDialog(this IServiceCollection services, string connectionString)
    {
        return services.AddTelegramDialog(
            _ => new DbContextOptionsBuilder<TelegramDialogDbContext>().UseNpgsql(connectionString).Options);
    }

    /// <summary>Adapter: scheduler-produced objects → typed <c>HandleEvent</c> calls.</summary>
    public sealed class TelegramDialogDispatcher(IScheduleService scheduler, WorkflowManager<TelegramUserContext> workflowManager)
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
                case FeedbackTimeout timeout:
                    await workflowManager.HandleEvent(timeout, null, CancellationToken.None);
                    break;
                default:
                    throw new NotSupportedException($"Unknown telegram dialog event {@event.GetType().Name}");
            }
        }
    }
}
