namespace QuartzScheduling;

/// <summary>The workflow's only side effect besides scheduling: tell the user something.</summary>
public interface INotificationSink
{
    Task NotifyAsync(string message);
}

/// <summary>Demo sink: prints to the console.</summary>
public sealed class ConsoleNotificationSink : INotificationSink
{
    public Task NotifyAsync(string message)
    {
        Console.WriteLine($"[notify] {message}");
        return Task.CompletedTask;
    }
}

/// <summary>Test sink: records every notification in order.</summary>
public sealed class RecordingNotificationSink : INotificationSink
{
    private readonly object _gate = new();
    private readonly List<string> _messages = [];

    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (_gate)
            {
                return _messages.ToList();
            }
        }
    }

    public Task NotifyAsync(string message)
    {
        lock (_gate)
        {
            _messages.Add(message);
        }
        return Task.CompletedTask;
    }
}
