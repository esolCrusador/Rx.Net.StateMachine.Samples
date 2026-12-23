namespace UserRegistrationDialog;

/// <summary>Outgoing chat abstraction. The console implementation prints; tests record.</summary>
public interface IChatService
{
    Task SendAsync(long chatId, string text);
    Task SendButtonsAsync(long chatId, string text, IReadOnlyCollection<(string Command, string Label)> buttons);
}

public sealed class ConsoleChatService(TextWriter output) : IChatService
{
    public async Task SendAsync(long chatId, string text) =>
        await output.WriteLineAsync($"[chat {chatId}] {text}");

    public async Task SendButtonsAsync(long chatId, string text, IReadOnlyCollection<(string Command, string Label)> buttons)
    {
        await output.WriteLineAsync($"[chat {chatId}] {text}");
        foreach (var (command, label) in buttons)
            await output.WriteLineAsync($"[chat {chatId}]   button: {label} ({command})");
    }
}

/// <summary>Produces future events (timeouts). Fake in tests, timer in the demo, Quartz in sample 11.</summary>
public interface IScheduleService
{
    Task ScheduleAsync(object @event, TimeSpan delay);
}

public sealed class RealScheduleService : IScheduleService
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

public sealed class ManualScheduleService : IScheduleService
{
    private readonly List<(TimeSpan DueIn, object Event)> _pending = new();
    private TimeSpan _now;

    public Func<object, Task>? Handler { get; set; }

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
