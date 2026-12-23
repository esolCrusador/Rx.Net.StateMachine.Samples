using System.Collections.Concurrent;

namespace FintechOrderSaga;

/// <summary>
/// Produces future events. The workflow side never knows which scheduler is behind
/// this interface — that is the point: a fake in tests, a timer here, Quartz in sample 11.
/// </summary>
public interface ISagaScheduler
{
    Task ScheduleAsync(object @event, TimeSpan delay);
}

/// <summary>Real timer-based scheduler used by the console demo. Handler is wired at startup.</summary>
public sealed class RealSagaScheduler : ISagaScheduler
{
    public Func<object, Task>? Handler { get; set; }

    public async Task ScheduleAsync(object @event, TimeSpan delay)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(delay);
            if (Handler != null)
                await Handler(@event);
        });
    }
}

/// <summary>Virtual-time scheduler for tests: events fire only when the test advances time.</summary>
public sealed class ManualSagaScheduler : ISagaScheduler
{
    private readonly List<(TimeSpan DueIn, object Event)> _pending = new();
    private TimeSpan _now;

    public Func<object, Task>? Handler { get; set; }
    public int PendingCount => _pending.Count;

    public Task ScheduleAsync(object @event, TimeSpan delay)
    {
        lock (_pending)
            _pending.Add((_now + delay, @event));
        return Task.CompletedTask;
    }

    public async Task AdvanceAsync(TimeSpan by)
    {
        _now += by;
        List<object> due;
        lock (_pending)
        {
            due = _pending.Where(p => p.DueIn <= _now).Select(p => p.Event).ToList();
            _pending.RemoveAll(p => p.DueIn <= _now);
        }

        foreach (var ev in due)
            if (Handler != null)
                await Handler(ev);
    }
}

/// <summary>Fake inventory with counters so tests can assert reserve/release happened exactly once.</summary>
public sealed class InventoryService
{
    private readonly object _lock = new();
    private readonly Dictionary<string, int> _stock = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SKU-1"] = 100,
        ["SKU-2"] = 0,
    };

    public int ReservedCount { get; private set; }
    public int ReleasedCount { get; private set; }

    public Task<bool> ReserveAsync(string sku, int quantity)
    {
        lock (_lock)
        {
            var available = _stock.GetValueOrDefault(sku);
            if (available < quantity)
                return Task.FromResult(false);

            _stock[sku] = available - quantity;
            ReservedCount++;
            return Task.FromResult(true);
        }
    }

    public Task ReleaseAsync(string sku, int quantity)
    {
        lock (_lock)
        {
            _stock[sku] = _stock.GetValueOrDefault(sku) + quantity;
            ReleasedCount++;
        }
        return Task.CompletedTask;
    }
}

/// <summary>
/// Fake payment gateway: "charges" asynchronously by scheduling a
/// <see cref="PaymentResultReceived"/> event through the same scheduler the workflow
/// uses for its timeout. Declines amounts above 1000. Set <see cref="AutoComplete"/> to
/// false to simulate a gateway that never answers (timeout path).
/// </summary>
public sealed class FakePaymentGateway(ISagaScheduler scheduler)
{
    private int _chargeCount;

    public bool AutoComplete { get; set; } = true;
    public TimeSpan CompletionDelay { get; set; } = TimeSpan.FromSeconds(2);
    public int ChargeCount => _chargeCount;

    public async Task ChargeAsync(Guid orderId, decimal amount)
    {
        Interlocked.Increment(ref _chargeCount);

        if (!AutoComplete)
            return;

        var succeeded = amount <= 1000m;
        await scheduler.ScheduleAsync(new PaymentResultReceived
        {
            OrderId = orderId,
            Succeeded = succeeded,
            Reason = succeeded ? null : $"amount {amount} exceeds limit 1000",
        }, CompletionDelay);
    }
}
