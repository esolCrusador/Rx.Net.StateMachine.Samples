using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text.Json;
using Rx.Net.StateMachine.EntityFramework;
using Rx.Net.StateMachine.Persistance;

namespace UserRegistrationDialog;

public static class RegistrationBootstrapper
{
    public static IServiceCollection AddRegistration(
        this IServiceCollection services,
        Func<IServiceProvider, DbContextOptions<RegistrationDbContext>> createOptions,
        IScheduleService? scheduler = null,
        IChatService? chat = null)
    {
        services.TryAddSingleton(new JsonSerializerOptions());
        services.AddSingleton(chat ?? new ConsoleChatService(Console.Out));
        services.AddSingleton(scheduler ?? new RealScheduleService());
        services.AddSingleton<RegistrationDispatcher>();

        return services
            .AddEFStateMachine()
            .WithContext<ChatUserContext>()
            .WithKey(ctx => ctx.ChatId)
            .AddAwaiterHandler<BotMessageReceived>(b => b.WithAwaiter<MessageAwaiter>())
            .AddAwaiterHandler<ButtonPressed>(b => b.WithAwaiter<ButtonAwaiter>())
            .AddAwaiterHandler<RegistrationTimeout>(b => b.WithAwaiter<RegistrationTimeoutAwaiter>())
            .WithDbContext(sp => new RegistrationDbContext(createOptions(sp)))
            .WithDefaultUnitOfWork()
            .AddStateMachine<ChatUserContext>()
            .AddWorkflows(typeof(RegistrationBootstrapper).Assembly);
    }

    public static IServiceCollection AddRegistration(this IServiceCollection services, string connectionString)
    {
        return services.AddRegistration(
            _ => new DbContextOptionsBuilder<RegistrationDbContext>().UseNpgsql(connectionString).Options);
    }

    /// <summary>Adapter: produced/delivered objects → typed <c>HandleEvent</c> calls.</summary>
    public sealed class RegistrationDispatcher(IScheduleService scheduler, WorkflowManager<ChatUserContext> workflowManager)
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
                case BotMessageReceived message:
                    await workflowManager.HandleEvent(message, null, CancellationToken.None);
                    break;
                case ButtonPressed button:
                    await workflowManager.HandleEvent(button, null, CancellationToken.None);
                    break;
                case RegistrationTimeout timeout:
                    await workflowManager.HandleEvent(timeout, null, CancellationToken.None);
                    break;
                default:
                    throw new NotSupportedException($"Unknown registration event {@event.GetType().Name}");
            }
        }
    }
}
