namespace PersistedApi;

/// <summary>Outbound notifications (here: "a decision is needed").</summary>
public interface INotificationService
{
    Task NotifyDecisionNeededAsync(ApprovalParameters parameters);
}

public sealed class ConsoleNotificationService(ILogger<ConsoleNotificationService> logger) : INotificationService
{
    public Task NotifyDecisionNeededAsync(ApprovalParameters parameters)
    {
        logger.LogInformation(
            "Decision needed for request {RequestId}: {Title} ({Amount})",
            parameters.RequestId, parameters.Title, parameters.Amount);
        return Task.CompletedTask;
    }
}

/// <summary>Produces <see cref="ApprovalTimeout"/> after a delay.</summary>
public interface IScheduleService
{
    Task ScheduleAsync(object @event, TimeSpan delay);
}

/// <summary>Production-shaped in-app timer (fire-and-forget). Durable version: sample 11 (Quartz).</summary>
public sealed class RealScheduleService : IScheduleService
{
    public Func<object, Task>? Handler { get; set; }

    public Task ScheduleAsync(object @event, TimeSpan delay)
    {
        _ = Task.Delay(delay).ContinueWith(async _ =>
        {
            if (Handler is not null)
            {
                await Handler(@event);
            }
        }, TaskScheduler.Default);
        return Task.CompletedTask;
    }
}

/// <summary>Virtual time for tests: nothing fires until <see cref="AdvanceAsync"/>.</summary>
public sealed class ManualScheduleService : IScheduleService
{
    private readonly List<(DateTimeOffset Due, object Event)> _pending = [];
    private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

    public Func<object, Task>? Handler { get; set; }

    public Task ScheduleAsync(object @event, TimeSpan delay)
    {
        lock (_pending)
        {
            _pending.Add((_now + delay, @event));
        }
        return Task.CompletedTask;
    }

    public async Task AdvanceAsync(TimeSpan by)
    {
        List<object> due;
        lock (_pending)
        {
            _now += by;
            due = _pending.Where(p => p.Due <= _now).Select(p => p.Event).ToList();
            _pending.RemoveAll(p => p.Due <= _now);
        }

        if (Handler is not null)
        {
            foreach (var @event in due)
            {
                await Handler(@event);
            }
        }
    }
}
