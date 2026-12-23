using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Rx.Net.StateMachine.EntityFramework;
using Rx.Net.StateMachine.Persistance;
using System.Text.Json;

namespace RabbitMqIntegration;

public static class RabbitOrderBootstrapper
{
    public static IServiceCollection AddRabbitOrderSaga(
        this IServiceCollection services,
        Func<IServiceProvider, DbContextOptions<OrderDbContext>> createOptions,
        IMessageQueueAdapter innerAdapter,
        ISimpleScheduler? scheduler = null)
    {
        services.TryAddSingleton(new JsonSerializerOptions());
        services.AddSingleton(new InnerMessageQueueAdapter(innerAdapter));
        services.AddScoped<BufferedMessageQueue>();
        services.AddScoped<IMessageQueueAdapter>(sp => sp.GetRequiredService<BufferedMessageQueue>());
        services.AddSingleton(scheduler ?? new RealSimpleScheduler());
        services.AddSingleton<RabbitOrderDispatcher>();

        // Flush buffered publishes atomically-ish with session persistence:
        // messages escape only when the handling that produced them is saved.
        // (Same hook shape as Wisk's FlushMessages() wiring.)
        services.BeforePersist(async (sp, _) =>
            await sp.GetRequiredService<BufferedMessageQueue>().FlushAsync());

        return services
            .AddEFStateMachine()
            .WithContext<OrderContext>()
            .WithKey(ctx => ctx.OrderId)
            .AddAwaiterHandler<PaymentResultReceived>(b => b.WithAwaiter<PaymentResultAwaiter>())
            .AddAwaiterHandler<PaymentTimeoutReached>(b => b.WithAwaiter<PaymentTimeoutAwaiter>())
            .WithDbContext(sp => new OrderDbContext(createOptions(sp)))
            .WithDefaultUnitOfWork()
            .AddStateMachine<OrderContext>()
            .AddWorkflows(typeof(RabbitOrderBootstrapper).Assembly);
    }

    /// <summary>Adapter: scheduler-produced objects → typed <c>HandleEvent</c> calls.</summary>
    public sealed class RabbitOrderDispatcher(ISimpleScheduler scheduler, WorkflowManager<OrderContext> workflowManager)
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
                case PaymentTimeoutReached timeout:
                    await workflowManager.HandleEvent(timeout, null, CancellationToken.None);
                    break;
                default:
                    throw new NotSupportedException($"Unknown rabbit order event {@event.GetType().Name}");
            }
        }
    }
}
