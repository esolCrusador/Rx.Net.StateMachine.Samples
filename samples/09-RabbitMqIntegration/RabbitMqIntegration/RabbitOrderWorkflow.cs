using Rx.Net.StateMachine;
using Rx.Net.StateMachine.Flow;
using Rx.Net.StateMachine.WorkflowFactories;

namespace RabbitMqIntegration;

public sealed class OrderParameters
{
    public required Guid OrderId { get; init; }
    public decimal Amount { get; init; }
    public TimeSpan PaymentTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Order saga whose integration events travel over RabbitMQ:
/// <c>order.created</c> on start, <c>order.completed</c>/<c>order.failed</c>
/// at the end, and the payment result consumed from <c>payment.result</c>.
/// All publishes go through the session-buffered adapter (flushed by the
/// bootstrapper's BeforePersist hook), never directly to the broker.
/// </summary>
public sealed class RabbitOrderWorkflow(
    IMessageQueueAdapter queue,
    ISimpleScheduler scheduler) : Workflow<OrderParameters>
{
    public const string Id = "RabbitOrderWorkflow-v1";

    public override string WorkflowId => Id;

    public override IFlow<string?> Execute(IFlow<OrderParameters> flow)
    {
        return flow
            .Persist("Initialized")
            .SelectAsync(async (parameters, scope) =>
            {
                if (!scope.TryGetStep<OrderParameters>("CreatedPublished", out _))
                {
                    await queue.PublishAsync("order.created", new OrderCreatedEvent
                    {
                        OrderId = parameters.OrderId,
                        Amount = parameters.Amount,
                    });
                }
                return parameters;
            })
            .Persist("CreatedPublished")
            .WhenAny("payment",
                flow => flow
                    .Select((parameters, scope) => scope.StopAndWait<PaymentResultReceived>(
                        "PaymentAwaited",
                        new PaymentResultAwaiter(parameters.OrderId))
                        .SelectAsync(async (PaymentResultReceived result, StateMachineScope innerScope) =>
                        {
                            // "PaymentHandled" is persisted right after this step:
                            // on replay it exists and the publish is skipped.
                            var alreadyHandled = innerScope.TryGetStep<object>("PaymentHandled", out var handledValue);
                            if (result.Succeeded)
                            {
                                if (!alreadyHandled)
                                {
                                    await queue.PublishAsync("order.completed", new OrderCompletedEvent
                                    {
                                        OrderId = parameters.OrderId,
                                    });
                                }
                                return (string?)$"paid:{parameters.OrderId}";
                            }

                            var reason = result.Reason ?? "declined";
                            if (!alreadyHandled)
                            {
                                await queue.PublishAsync("order.failed", new OrderFailedEvent
                                {
                                    OrderId = parameters.OrderId,
                                    Reason = reason,
                                });
                            }
                            return (string?)$"failed:{reason}";
                        })
                        .Persist("PaymentHandled")),
                flow => flow
                    .SelectAsync(async (OrderParameters parameters, StateMachineScope scope) =>
                    {
                        // Persist("TimeoutScheduled") below guards against double-scheduling on replay.
                        if (!scope.TryGetStep<OrderParameters>("TimeoutScheduled", out _))
                        {
                            await scheduler.ScheduleAsync(
                                new PaymentTimeoutReached { OrderId = parameters.OrderId },
                                parameters.PaymentTimeout);
                        }
                        return parameters;
                    })
                    .Persist("TimeoutScheduled")
                    .Select((parameters, scope) => scope.StopAndWait<PaymentTimeoutReached>(
                        "PaymentTimeout",
                        new PaymentTimeoutAwaiter(parameters.OrderId))
                        .SelectAsync(async (PaymentTimeoutReached timeoutEvent, StateMachineScope innerScope) =>
                        {
                            if (!innerScope.TryGetStep<object>("PaymentHandled", out var handledValue))
                            {
                                await queue.PublishAsync("order.failed", new OrderFailedEvent
                                {
                                    OrderId = parameters.OrderId,
                                    Reason = $"payment timeout for order {parameters.OrderId}",
                                });
                            }
                            return (string?)$"failed:payment timeout for order {parameters.OrderId}";
                        })
                        .Persist("PaymentHandled")));
    }
}
