using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text.Json;
using Rx.Net.StateMachine.EntityFramework;
using Rx.Net.StateMachine.Persistance;

namespace FintechOrderSaga;

public static class OrderSagaBootstrapper
{
    /// <summary>
    /// The full production wiring, identical in shape to Wisk/AddProcess:
    /// EF-backed sessions on PostgreSQL, awaiter handlers per external event,
    /// workflows resolved from this assembly. The <paramref name="createOptions"/>
    /// factory lets tests swap the database (InMemory for Fast, Testcontainers for Slow)
    /// without touching workflow code.
    /// </summary>
    public static IServiceCollection AddOrderSaga(
        this IServiceCollection services,
        Func<IServiceProvider, DbContextOptions<OrderSagaDbContext>> createOptions,
        ISagaScheduler? scheduler = null)
    {
        // Session items/steps/context are (de)serialized with this instance.
        services.TryAddSingleton(new JsonSerializerOptions());

        services.AddSingleton<InventoryService>();
        services.AddSingleton(scheduler ?? new RealSagaScheduler());
        services.AddSingleton<FakePaymentGateway>();

        // Lets the real scheduler deliver events back into the workflow manager.
        // (In tests, ManualSagaScheduler.Handler is wired the same way by the test context.)
        services.AddSingleton<OrderEventDispatcher>();

        return services
            .AddEFStateMachine()
            .WithContext<ShopperContext>()
            .WithKey(ctx => ctx.ShopperId)
            .AddAwaiterHandler<PaymentResultReceived>(b => b.WithAwaiter<PaymentResultAwaiter>())
            .AddAwaiterHandler<PaymentTimeoutReached>(b => b.WithAwaiter<PaymentTimeoutAwaiter>())
            // SessionCancelled / BeforeSessionCancelled / Unreachable handlers are
            // registered by default in WithKey(...).
            .WithDbContext(sp => new OrderSagaDbContext(createOptions(sp)))
            .WithDefaultUnitOfWork()
            .AddStateMachine<ShopperContext>()
            .AddWorkflows(typeof(OrderSagaBootstrapper).Assembly);
    }

    public static IServiceCollection AddOrderSaga(this IServiceCollection services, string connectionString, ISagaScheduler? scheduler = null)
    {
        return services.AddOrderSaga(
            _ => new DbContextOptionsBuilder<OrderSagaDbContext>()
                .UseNpgsql(connectionString)
                .Options,
            scheduler);
    }

    /// <summary>Thin adapter: scheduler-produced objects → typed <c>HandleEvent</c> calls.</summary>
    public sealed class OrderEventDispatcher(ISagaScheduler scheduler, WorkflowManager<ShopperContext> workflowManager)
    {
        public void Wire()
        {
            switch (scheduler)
            {
                case RealSagaScheduler real:
                    real.Handler = DispatchAsync;
                    break;
                case ManualSagaScheduler manual:
                    manual.Handler = DispatchAsync;
                    break;
            }
        }

        public async Task DispatchAsync(object @event)
        {
            switch (@event)
            {
                case PaymentResultReceived payment:
                    await workflowManager.HandleEvent(payment, null, CancellationToken.None);
                    break;
                case PaymentTimeoutReached timeout:
                    await workflowManager.HandleEvent(timeout, null, CancellationToken.None);
                    break;
                default:
                    throw new NotSupportedException($"Unknown saga event {@event.GetType().Name}");
            }
        }
    }
}
