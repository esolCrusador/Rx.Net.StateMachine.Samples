namespace ParallelAndLoops;

/// <summary>Delivers an object after a delay: the retry timer of the publish loop.</summary>
public interface ISimpleScheduler
{
    Task ScheduleAsync(object @event, TimeSpan delay);
}

/// <summary>Production-shaped: a real timer. (Durable scheduling is sample 11.)</summary>
public sealed class RealSimpleScheduler : ISimpleScheduler
{
    public Func<object, Task>? Handler { get; set; }

    public Task ScheduleAsync(object @event, TimeSpan delay)
    {
        // Fire-and-forget: awaiting the delay here would block the workflow
        // handling that is supposed to park on the awaiter meanwhile.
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

/// <summary>Virtual time for tests/demo: nothing fires until <see cref="AdvanceAsync"/>.</summary>
public sealed class ManualSimpleScheduler : ISimpleScheduler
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

/// <summary>One publish attempt's outcome. <see cref="Attempt"/> is 1-based.</summary>
public sealed class PublishOutcome
{
    public required bool Published { get; init; }
    public required int Attempt { get; init; }
}

/// <summary>
/// Fake downstream publisher: fails the first <see cref="FailFirstAttempts"/> attempts, then succeeds.
/// Its attempt counter doubles as the loop's progress signal — the workflow reads
/// it from the outcome instead of keeping its own counter across resumes.
/// </summary>
public sealed class FakePublisher
{
    private int _attempts;

    public int FailFirstAttempts { get; set; }

    public int Attempts => _attempts;

    public Task<PublishOutcome> TryPublishAsync(int reportId)
    {
        var attempt = Interlocked.Increment(ref _attempts);
        return Task.FromResult(new PublishOutcome
        {
            Published = attempt > FailFirstAttempts,
            Attempt = attempt,
        });
    }
}

/// <summary>Outbound human notifications (approval requests, cleanup logs).</summary>
public interface INotifier
{
    Task SendAsync(string text);
}

public sealed class ConsoleNotifier(TextWriter output) : INotifier
{
    public Task SendAsync(string text)
    {
        output.WriteLine($"[notify] {text}");
        return Task.CompletedTask;
    }
}
