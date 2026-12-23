using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace RabbitMqIntegration;

/// <summary>Publishing surface the workflow sees. Implementations: RabbitMQ (below), recording (tests).</summary>
public interface IMessageQueueAdapter
{
    Task PublishAsync(string routingKey, object payload);
}

/// <summary>
/// Holder so <see cref="BufferedMessageQueue"/> can depend on the inner
/// adapter without a DI cycle (it is itself registered as
/// <see cref="IMessageQueueAdapter"/>).
/// </summary>
public sealed class InnerMessageQueueAdapter(IMessageQueueAdapter inner)
{
    public IMessageQueueAdapter Inner { get; } = inner;
}

/// <summary>
/// Session-buffered publisher — the mini version of Wisk's
/// <c>IMessageQueueSession.FlushMessages()</c> pattern. Workflow steps only
/// <em>buffer</em> messages (scoped to one handling); the bootstrapper's
/// <c>BeforePersist</c> hook calls <see cref="FlushAsync"/> right before the
/// session state is saved, so a message never escapes for an order whose
/// state failed to persist (and vice versa, the buffer dies with the handling
/// if persistence never happens). Production Wisk uses EsoTech.MessageQueue
/// behind the same shape — workflow code does not change.
/// </summary>
public sealed class BufferedMessageQueue(InnerMessageQueueAdapter holder) : IMessageQueueAdapter
{
    private readonly IMessageQueueAdapter _inner = holder.Inner;
    private readonly List<(string RoutingKey, object Payload)> _buffer = [];

    public int BufferedCount => _buffer.Count;

    public Task PublishAsync(string routingKey, object payload)
    {
        _buffer.Add((routingKey, payload));
        return Task.CompletedTask;
    }

    public async Task FlushAsync()
    {
        if (_buffer.Count == 0)
        {
            return;
        }

        var pending = _buffer.ToArray();
        _buffer.Clear();
        foreach (var (routingKey, payload) in pending)
        {
            await _inner.PublishAsync(routingKey, payload);
        }
    }
}

/// <summary>Test/demo double: records instead of sending.</summary>
public sealed class RecordingMessageQueueAdapter : IMessageQueueAdapter
{
    public List<(string RoutingKey, object Payload)> Published { get; } = [];

    public Task PublishAsync(string routingKey, object payload)
    {
        lock (Published)
        {
            Published.Add((routingKey, payload));
        }
        return Task.CompletedTask;
    }
}

public sealed record RabbitMqOptions(string Host = "127.0.0.1", int Port = 25672, string UserName = "guest", string Password = "guest");

/// <summary>
/// Thin adapter over the official RabbitMQ.Client: JSON publish to the
/// <c>rxsm.events</c> topic exchange, and a consumer that turns
/// <c>payment.result</c> messages into typed events for a handler
/// (the host wires the handler to <c>WorkflowManager.HandleEvent</c>).
/// </summary>
public sealed class RabbitMqMessageQueueAdapter(
    RabbitMqOptions options,
    ILogger<RabbitMqMessageQueueAdapter>? logger = null) : IMessageQueueAdapter, IAsyncDisposable
{
    public const string ExchangeName = "rxsm.events";
    public const string PaymentResultsQueue = "rxsm.payment-results";

    private IConnection? _connection;
    private IChannel? _channel;
    private readonly SemaphoreSlim _connectLock = new(1, 1);

    public async Task PublishAsync(string routingKey, object payload)
    {
        var channel = await EnsureChannelAsync();
        var body = JsonSerializer.SerializeToUtf8Bytes(payload, payload.GetType());

        var properties = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
            Headers = TraceHeaders(),
        };

        await channel.BasicPublishAsync(
            exchange: ExchangeName,
            routingKey: routingKey,
            mandatory: false,
            basicProperties: properties,
            body: body);

        logger?.LogInformation("Published {RoutingKey}: {Payload}", routingKey, Encoding.UTF8.GetString(body));
    }

    /// <summary>
    /// Starts consuming payment results. The handler receives typed events;
    /// ack happens only after the handler completes (at-least-once delivery —
    /// duplicate deliveries are safe because awaiters are idempotent).
    /// </summary>
    public async Task StartConsumingPaymentResultsAsync(
        Func<PaymentResultReceived, Task> handler,
        CancellationToken cancellationToken = default)
    {
        var channel = await EnsureChannelAsync(cancellationToken);
        await DeclareExchangeAsync(channel, cancellationToken);

        await channel.QueueDeclareAsync(
            queue: PaymentResultsQueue, durable: true, exclusive: false, autoDelete: false,
            cancellationToken: cancellationToken);
        await channel.QueueBindAsync(
            queue: PaymentResultsQueue, exchange: ExchangeName, routingKey: "payment.result",
            cancellationToken: cancellationToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, ea) =>
        {
            try
            {
                var paymentResult = JsonSerializer.Deserialize<PaymentResultReceived>(ea.Body.Span)
                    ?? throw new InvalidOperationException("Empty payment.result payload.");
                await handler(paymentResult);
                await channel.BasicAckAsync(ea.DeliveryTag, multiple: false);
            }
            catch (Exception ex)
            {
                logger?.LogError(ex, "Failed to handle payment.result delivery {Tag}; rejecting.", ea.DeliveryTag);
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false);
            }
        };

        await channel.BasicConsumeAsync(
            queue: PaymentResultsQueue, autoAck: false, consumer: consumer,
            cancellationToken: cancellationToken);

        logger?.LogInformation("Consuming {Queue} (binding {Exchange}/payment.result)", PaymentResultsQueue, ExchangeName);
    }

    private async Task<IChannel> EnsureChannelAsync(CancellationToken cancellationToken = default)
    {
        if (_channel is { IsClosed: false })
        {
            return _channel;
        }

        await _connectLock.WaitAsync(cancellationToken);
        try
        {
            if (_channel is { IsClosed: false })
            {
                return _channel;
            }

            _connection?.Dispose();
            _channel?.Dispose();

            // RabbitMQ.Client v7: consumers are async by default (DispatchConsumersAsync was removed).
            var factory = new ConnectionFactory
            {
                HostName = options.Host,
                Port = options.Port,
                UserName = options.UserName,
                Password = options.Password,
            };

            _connection = await factory.CreateConnectionAsync(cancellationToken);
            _channel = await _connection.CreateChannelAsync(cancellationToken: cancellationToken);
            await DeclareExchangeAsync(_channel, cancellationToken);
            return _channel;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private static Task DeclareExchangeAsync(IChannel channel, CancellationToken cancellationToken)
        => channel.ExchangeDeclareAsync(
            exchange: ExchangeName, type: ExchangeType.Topic, durable: true,
            cancellationToken: cancellationToken);

    /// <summary>
    /// W3C trace-context propagation, opportunistically: if an ambient
    /// <see cref="Activity"/> exists, stamp its ids into a <c>traceparent</c>
    /// header. No ActivitySource is created here — distributed tracing is
    /// deferred to a later opt-in phase (see repo AGENTS.md); this only
    /// forwards whatever context the host already has.
    /// </summary>
    private static Dictionary<string, object?>? TraceHeaders()
    {
        var activity = Activity.Current;
        return activity is null
            ? null
            : new Dictionary<string, object?>
            {
                ["traceparent"] = $"00-{activity.TraceId}-{activity.SpanId}-{((activity.ActivityTraceFlags & ActivityTraceFlags.Recorded) != 0 ? "01" : "00")}",
            };
    }

    public async ValueTask DisposeAsync()
    {
        _channel?.Dispose();
        if (_connection is not null)
        {
            await _connection.CloseAsync();
            _connection.Dispose();
        }
        _connectLock.Dispose();
    }
}
