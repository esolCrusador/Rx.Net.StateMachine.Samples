using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rx.Net.StateMachine.Persistance;

namespace RabbitMqIntegration;

/// <summary>Host operations: start an order, feed it payment results, read results.</summary>
public static class RabbitOrderRunner
{
    /// <summary>Sessions FK to the context row — seed the order once (idempotent).</summary>
    public static async Task EnsureOrderAsync(DbContextOptions<OrderDbContext> options, Guid orderId, decimal amount, CancellationToken cancellationToken = default)
    {
        await using var db = new OrderDbContext(options);
        if (await db.Set<OrderContext>().FindAsync(new object[] { orderId }, cancellationToken) is null)
        {
            db.Add(new OrderContext { OrderId = orderId, Amount = amount });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public static async Task<Guid> StartAsync(IServiceProvider services, OrderParameters parameters, CancellationToken cancellationToken = default)
    {
        services.GetRequiredService<RabbitOrderBootstrapper.RabbitOrderDispatcher>().Wire();

        var workflowManager = services.GetRequiredService<WorkflowManager<OrderContext>>();
        var context = new OrderContext { OrderId = parameters.OrderId, Amount = parameters.Amount };
        var handling = await workflowManager
            .Start<OrderParameters>(context, parameters)
            .Workflow<RabbitOrderWorkflow>(cancellationToken);

        return handling.SessionId
            ?? throw new InvalidOperationException("Workflow start did not return a session id.");
    }

    /// <summary>Deliver a payment result (called by the RabbitMQ consumer adapter in real mode).</summary>
    public static Task DeliverPaymentResultAsync(IServiceProvider services, PaymentResultReceived paymentResult, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<OrderContext>>();
        return workflowManager.HandleEvent(paymentResult, null, cancellationToken);
    }

    public static Task<string?> WaitForResultAsync(IServiceProvider services, Guid sessionId, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<OrderContext>>();
        return workflowManager.GetResult(sessionId, cancellationToken);
    }
}
