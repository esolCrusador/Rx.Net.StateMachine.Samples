using Rx.Net.StateMachine.Events;

namespace RabbitMqIntegration;

/// <summary>
/// Arrives from the payment service over RabbitMQ
/// (routing key <c>payment.result</c>, see <see cref="RabbitMqMessageQueueAdapter"/>).
/// </summary>
public sealed class PaymentResultReceived
{
    public required Guid OrderId { get; init; }
    public bool Succeeded { get; init; }
    public string? Reason { get; init; }
}

/// <summary>Produced by the in-process scheduler when the payment service is silent too long.</summary>
public sealed class PaymentTimeoutReached
{
    public required Guid OrderId { get; init; }
}

/// <summary>Published by the workflow when an order starts.</summary>
public sealed class OrderCreatedEvent
{
    public required Guid OrderId { get; init; }
    public decimal Amount { get; init; }
}

/// <summary>Published by the workflow on successful payment.</summary>
public sealed class OrderCompletedEvent
{
    public required Guid OrderId { get; init; }
}

/// <summary>Published by the workflow on decline/timeout (compensation trigger for downstream).</summary>
public sealed class OrderFailedEvent
{
    public required Guid OrderId { get; init; }
    public required string Reason { get; init; }
}

public sealed class PaymentResultAwaiter : IEventAwaiter<PaymentResultReceived>
{
    public PaymentResultAwaiter(Guid orderId) => AwaiterId = $"payment-result-{orderId:N}";

    public PaymentResultAwaiter(PaymentResultReceived @event) => AwaiterId = $"payment-result-{@event.OrderId:N}";

    public string AwaiterId { get; }
}

public sealed class PaymentTimeoutAwaiter : IEventAwaiter<PaymentTimeoutReached>
{
    public PaymentTimeoutAwaiter(Guid orderId) => AwaiterId = $"payment-timeout-{orderId:N}";

    public PaymentTimeoutAwaiter(PaymentTimeoutReached @event) => AwaiterId = $"payment-timeout-{@event.OrderId:N}";

    public string AwaiterId { get; }
}
