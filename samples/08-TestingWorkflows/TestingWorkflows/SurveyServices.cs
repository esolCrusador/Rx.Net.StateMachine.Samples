namespace TestingWorkflows;

/// <summary>Outbound chat operations. Tests substitute a recording double — no mocking framework needed.</summary>
public interface IChatService
{
    Task SendAsync(long participantId, string text);
}

public sealed class ConsoleChatService(TextWriter output) : IChatService
{
    public Task SendAsync(long participantId, string text)
    {
        output.WriteLine($"[chat {participantId}] {text}");
        return Task.CompletedTask;
    }
}

/// <summary>Produces <see cref="SurveyTimeout"/> after a delay.</summary>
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

/// <summary>
/// Virtual time for tests: nothing fires until <see cref="AdvanceAsync"/>.
/// This is what makes timeout facts deterministic in both tiers — the test
/// moves time, the workflow cannot tell the difference.
/// </summary>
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
