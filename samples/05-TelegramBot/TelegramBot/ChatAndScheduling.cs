namespace TelegramBot;

/// <summary>Outbound chat operations the workflow needs — implemented by the console fake (simulate) or Telegram (real).</summary>
public interface IChatService
{
    Task SendAsync(long chatId, string text);

    Task SendButtonsAsync(long chatId, string text, IReadOnlyCollection<(string Command, string Label)> buttons);
}

/// <summary>Console implementation used by `--simulate` and by tests-adjacent demos.</summary>
public sealed class ConsoleChatService(TextWriter output) : IChatService
{
    public Task SendAsync(long chatId, string text)
    {
        output.WriteLine($"[chat {chatId}] {text}");
        return Task.CompletedTask;
    }

    public Task SendButtonsAsync(long chatId, string text, IReadOnlyCollection<(string Command, string Label)> buttons)
    {
        output.WriteLine($"[chat {chatId}] {text}");
        foreach (var (command, label) in buttons)
        {
            output.WriteLine($"[chat {chatId}]   button: {label} ({command})");
        }
        return Task.CompletedTask;
    }
}

/// <summary>Produces <see cref="FeedbackTimeout"/> after a delay: the feedback dialog's patience.</summary>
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
