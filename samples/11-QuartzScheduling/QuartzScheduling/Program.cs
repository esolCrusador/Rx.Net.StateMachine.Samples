using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using QuartzScheduling;

// Sample 11 — QuartzScheduling.
// A booking workflow whose reminders and hard deadline are Quartz jobs in a
// persistent store (same PostgreSQL database as the session tables).
// Modes:
//   (default)  --confirm after a couple of reminders arrive
//   --expire   never confirm: reminders run out -> expired
//   --deadline deadline fires before any reminder -> expired
// Connection: RXSM_QUARTZ_CONNECTION env var, default = compose Postgres on 15432.

var mode = args.Contains("--expire") ? "expire"
    : args.Contains("--deadline") ? "deadline"
    : "confirm";

var connectionString = Environment.GetEnvironmentVariable("RXSM_QUARTZ_CONNECTION")
    ?? "Host=127.0.0.1;Port=15432;Database=rxsm_quartz;Username=postgres;Password=postgres";

var options = new DbContextOptionsBuilder<BookingDbContext>()
    .UseNpgsql(connectionString)
    .Options;

var bookingId = DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 1_000_000_000;
var title = $"Team offsite ({mode} demo)";

await using (var db = new BookingDbContext(options))
{
    await db.Database.EnsureCreatedAsync();
}
await QuartzSchema.EnsureCreatedAsync(connectionString);
await BookingRunner.EnsureBookingAsync(options, bookingId, title);

var jobFactory = new MutableServiceProviderJobFactory();
var scheduler = await BookingQuartzSchedulerFactory.CreateAsync(jobFactory, connectionString);
var notifications = new PrintingNotificationSink();

var services = new ServiceCollection();
services.AddLogging(logging => logging.AddConsole().SetMinimumLevel(LogLevel.Warning));
services.AddBookingSaga(_ => options, scheduler, notifications);
var provider = services.BuildServiceProvider();
jobFactory.Provider = provider;
await scheduler.Start();

Console.WriteLine($"[demo] mode={mode} booking={bookingId} — triggers live in PostgreSQL (QRTZ_* tables).");
Console.WriteLine("[demo] Tip: while this runs, `SELECT trigger_name, trigger_group FROM qrtz_triggers;` shows the booking's triggers.");

try
{
    var parameters = mode switch
    {
        "expire" => new BookingParameters
        {
            BookingId = bookingId,
            Title = title,
            DeadlineDelay = TimeSpan.FromSeconds(60),
            ReminderCronExpression = "0/2 * * * * ?", // every 2 seconds
            MaxReminders = 3,
        },
        "deadline" => new BookingParameters
        {
            BookingId = bookingId,
            Title = title,
            DeadlineDelay = TimeSpan.FromSeconds(3),
            ReminderCronExpression = "0 0 12 * * ?", // daily at noon — never in this demo
            MaxReminders = 5,
        },
        _ => new BookingParameters
        {
            BookingId = bookingId,
            Title = title,
            DeadlineDelay = TimeSpan.FromSeconds(60),
            ReminderCronExpression = "0/2 * * * * ?",
            MaxReminders = 5,
        },
    };

    var sessionId = await BookingRunner.StartAsync(provider, parameters);
    Console.WriteLine($"[demo] started session {sessionId}");

    if (mode == "confirm")
    {
        // Wait until at least two cron reminders have been delivered, then confirm.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (notifications.ReminderCount < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(250);
        }

        Console.WriteLine("[demo] delivering user confirmation");
        await BookingRunner.DeliverConfirmedAsync(provider, bookingId);
    }

    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    var result = await BookingRunner.WaitForResultAsync(provider, sessionId, cts.Token);
    Console.WriteLine($"[demo] workflow result: {result}");

    // Cleanup proof: the workflow deletes its Quartz jobs on completion.
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(
        "SELECT count(*) FROM qrtz_triggers WHERE trigger_group = 'bookings' AND trigger_name IN ('deadline-' || $1, 'reminder-' || $1)",
        connection);
    command.Parameters.AddWithValue(bookingId);
    var remaining = (long)(await command.ExecuteScalarAsync())!;
    Console.WriteLine($"[demo] booking triggers left in Quartz: {remaining} (expected 0)");
}
finally
{
    await scheduler.Shutdown();
    await provider.DisposeAsync();
}

/// <summary>Console sink that also counts reminders, so the demo can react to them.</summary>
sealed class PrintingNotificationSink : INotificationSink
{
    private int _reminders;

    public int ReminderCount => _reminders;

    public Task NotifyAsync(string message)
    {
        if (message.StartsWith("Reminder #", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref _reminders);
        }
        Console.WriteLine($"[notify] {message}");
        return Task.CompletedTask;
    }
}
