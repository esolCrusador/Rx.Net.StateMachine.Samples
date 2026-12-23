using Rx.Net.StateMachine.Events;

namespace FintechOrderSaga;

/// <summary>External event: the payment gateway finished (or refused) a charge.</summary>
public sealed class PaymentResultReceived
{
    public required Guid OrderId { get; init; }
    public required bool Succeeded { get; init; }
    public string? Reason { get; init; }
}

/// <summary>External event: the payment did not arrive within the allowed window (produced by a scheduler).</summary>
public sealed class PaymentTimeoutReached
{
    public required Guid OrderId { get; init; }
}

/// <summary>Routes <see cref="PaymentResultReceived"/> to the session waiting for this order.</summary>
public sealed class PaymentResultAwaiter : IEventAwaiter<PaymentResultReceived>
{
    public Guid OrderId { get; }
    public string AwaiterId => $"payment-result-{OrderId:N}";

    public PaymentResultAwaiter(Guid orderId) => OrderId = orderId;

    public PaymentResultAwaiter(PaymentResultReceived @event) : this(@event.OrderId)
    {
    }
}

/// <summary>Routes <see cref="PaymentTimeoutReached"/> to the session waiting for this order.</summary>
public sealed class PaymentTimeoutAwaiter : IEventAwaiter<PaymentTimeoutReached>
{
    public Guid OrderId { get; }
    public string AwaiterId => $"payment-timeout-{OrderId:N}";

    public PaymentTimeoutAwaiter(Guid orderId) => OrderId = orderId;

    public PaymentTimeoutAwaiter(PaymentTimeoutReached @event) : this(@event.OrderId)
    {
    }
}
