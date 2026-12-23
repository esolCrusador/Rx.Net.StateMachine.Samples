using Rx.Net.StateMachine.Events;
using Rx.Net.StateMachine.Flow;
using Rx.Net.StateMachine.WorkflowFactories;

namespace FintechOrderSaga;

public sealed class OrderParameters
{
    public required Guid OrderId { get; init; }
    public required string Sku { get; init; }
    public int Quantity { get; init; }
    public decimal Amount { get; init; }
    public TimeSpan PaymentTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Order saga: reserve stock → charge the payment gateway → await the result,
/// racing a payment timeout and a graceful-cancellation branch (<c>WhenAny</c>).
/// Every side-effecting step is followed by <c>Persist(...)</c>, so a restart or a
/// late event resumes after the last completed step instead of repeating it.
/// Compensation (release stock) runs on the decline, timeout, and cancel paths.
/// </summary>
public sealed class OrderWorkflow(
    InventoryService inventory,
    FakePaymentGateway paymentGateway,
    ISagaScheduler scheduler) : Workflow<OrderParameters>
{
    public const string Id = "OrderWorkflow-v1";

    public override string WorkflowId => Id;

    public override IFlow<string?> Execute(IFlow<OrderParameters> flow)
    {
        // Persisting the parameters first is essential: on resume (a later event)
        // the workflow is re-executed WITHOUT its original source value, and the
        // persisted step is what hands the parameters back to every thread.
        return flow
            .Persist("Initialized")
            .WhenAny("main",
                MainFlow,
                TimeoutFlow,
                CancelFlow);
    }

    private IFlow<string?> MainFlow(IFlow<OrderParameters> flow)
    {
        return flow
            .Tap((parameters, scope) => scope.AddOrUpdateItem("Order", () => parameters, _ => parameters))
            .SelectAsync(async (parameters, scope) =>
            {
                var reserved = await inventory.ReserveAsync(parameters.Sku, parameters.Quantity);
                await scope.AddItemAsync("Reserved", reserved);
                return parameters;
            })
            .Persist("StockReserved")
            .SelectAsync(async (parameters, scope) =>
            {
                if (scope.GetItem<bool>("Reserved"))
                    await paymentGateway.ChargeAsync(parameters.OrderId, parameters.Amount);
                return parameters;
            })
            .Persist("PaymentRequested")
            // Out of stock: feed a synthetic declined result through the same
            // compensation path instead of waiting for a payment that will never come.
            .Select((parameters, scope) => scope.GetItem<bool>("Reserved")
                ? scope.StopAndWait<PaymentResultReceived>("PaymentAwaited", new PaymentResultAwaiter(parameters.OrderId))
                : scope.StartFlow(new PaymentResultReceived
                {
                    OrderId = parameters.OrderId,
                    Succeeded = false,
                    Reason = $"out of stock: {parameters.Sku}",
                }))
            .SelectAsync(async (payment, scope) =>
            {
                var order = scope.GetItem<OrderParameters>("Order");
                if (payment.Succeeded)
                    return (string?)$"paid:{order.OrderId}";

                if (scope.GetItem<bool>("Reserved"))
                    await inventory.ReleaseAsync(order.Sku, order.Quantity);
                return (string?)$"failed:{payment.Reason ?? "payment declined"}";
            });
    }

    private IFlow<string?> TimeoutFlow(IFlow<OrderParameters> flow)
    {
        return flow
            .SelectAsync(async (parameters, scope) =>
            {
                scope.AddOrUpdateItem("Order", () => parameters, _ => parameters);
                await scheduler.ScheduleAsync(new PaymentTimeoutReached { OrderId = parameters.OrderId }, parameters.PaymentTimeout);
                return parameters.OrderId;
            })
            .Persist("TimeoutScheduled")
            .StopAndWait().For<PaymentTimeoutReached>("PaymentTimeout", orderId => new PaymentTimeoutAwaiter(orderId))
            .SelectAsync(async (_, scope) =>
            {
                var order = scope.GetItem<OrderParameters>("Order");
                await inventory.ReleaseAsync(order.Sku, order.Quantity);
                return (string?)$"failed:payment timeout for order {order.OrderId}";
            });
    }

    private IFlow<string?> CancelFlow(IFlow<OrderParameters> flow)
    {
        return flow
            .Tap((parameters, scope) => scope.AddOrUpdateItem("Order", () => parameters, _ => parameters))
            .Select((parameters, scope) => scope.StopAndWait<SessionCancelled>("Cancelled", new SessionCancelledAwaiter(scope.SessionId)))
            .SelectAsync(async (_, scope) =>
            {
                var order = scope.GetItem<OrderParameters>("Order");
                await inventory.ReleaseAsync(order.Sku, order.Quantity);
                return (string?)$"cancelled:order {order.OrderId}";
            });
    }
}
