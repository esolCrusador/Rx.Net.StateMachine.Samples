using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rx.Net.StateMachine.Persistance;

namespace FintechOrderSaga;

/// <summary>Console-facing orchestration: start an order, wait for the saga result.</summary>
public static class OrderRunner
{
    public static ShopperContext Alice { get; } = new() { ShopperId = 1, FullName = "Alice" };

    /// <summary>Sessions FK to the context row — seed Alice once (idempotent).</summary>
    public static async Task EnsureAliceAsync(DbContextOptions<OrderSagaDbContext> options, CancellationToken cancellationToken = default)
    {
        await using var db = new OrderSagaDbContext(options);
        if (await db.Set<ShopperContext>().FindAsync(new object[] { Alice.ShopperId }, cancellationToken) is null)
        {
            db.Add(new ShopperContext { ShopperId = Alice.ShopperId, FullName = Alice.FullName });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>Connects the scheduler to this container's workflow manager. Call once per container.</summary>
    public static void WireDispatcher(IServiceProvider services)
        => services.GetRequiredService<OrderSagaBootstrapper.OrderEventDispatcher>().Wire();

    /// <summary>Deliver a payment result as an external event (webhook / redelivery after a restart).</summary>
    public static Task DeliverPaymentResultAsync(IServiceProvider services, PaymentResultReceived paymentResult, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<ShopperContext>>();
        return workflowManager.HandleEvent(paymentResult, null, cancellationToken);
    }

    public static async Task<Guid> StartOrderAsync(
        IServiceProvider services,
        OrderParameters parameters,
        CancellationToken cancellationToken = default)
    {
        WireDispatcher(services);

        var workflowManager = services.GetRequiredService<WorkflowManager<ShopperContext>>();
        var handling = await workflowManager
            .Start<OrderParameters>(Alice, parameters)
            .Workflow<OrderWorkflow>(cancellationToken);

        return handling.SessionId
            ?? throw new InvalidOperationException("Workflow start did not return a session id.");
    }

    public static Task<string?> WaitForResultAsync(
        IServiceProvider services,
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<ShopperContext>>();
        return workflowManager.GetResult(sessionId, cancellationToken);
    }

    public static OrderParameters Order(decimal amount, TimeSpan? paymentTimeout = null) => new()
    {
        OrderId = Guid.NewGuid(),
        Sku = "SKU-1",
        Quantity = 1,
        Amount = amount,
        PaymentTimeout = paymentTimeout ?? TimeSpan.FromSeconds(30),
    };
}
