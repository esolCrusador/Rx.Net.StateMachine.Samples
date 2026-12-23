using TelegramBot;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Telegram.Bot;

// Modes:
//   (default) / --simulate   scripted feedback dialog over the console chat (no token needed)
//   --simulate-timeout       user rates but never comments -> timeout
//   --real                   real Telegram bot LONG POLLING (needs TELEGRAM_BOT_TOKEN env var)
// Connection string: env ConnectionStrings__Telegram, else the docker-compose default.

var mode = args.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal)) ?? "--simulate";
var connectionString =
    Environment.GetEnvironmentVariable("ConnectionStrings__Telegram")
    ?? "Host=127.0.0.1;Port=15432;Database=rxsm_telegram;Username=postgres;Password=postgres";

var options = new DbContextOptionsBuilder<TelegramDialogDbContext>().UseNpgsql(connectionString).Options;
using (var db = new TelegramDialogDbContext(options))
{
    await db.Database.EnsureCreatedAsync();
}

if (mode == "--real")
{
    var token = Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN");
    if (string.IsNullOrWhiteSpace(token))
    {
        Console.Error.WriteLine(
            "TELEGRAM_BOT_TOKEN is not set. Create a bot with @BotFather on Telegram " +
            "(/newbot), then run: $env:TELEGRAM_BOT_TOKEN = '<your token>' and retry with --real.");
        return 2;
    }

    var client = new TelegramBotClient(token);
    var services = new ServiceCollection();
    services.AddLogging(logging => logging.AddConsole().SetMinimumLevel(LogLevel.Information));
    services.AddTelegramDialog(_ => options, chat: new TelegramChatService(client));
    await using var provider = services.BuildServiceProvider();

    var logger = provider.GetRequiredService<ILogger<TelegramPollingAdapter>>();
    var adapter = new TelegramPollingAdapter(
        provider,
        chatId => FeedbackRunner.EnsureUserAsync(options, chatId),
        logger);

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };

    await adapter.StartAsync(client, cts.Token);
    Console.WriteLine("Bot is polling. Send it /start on Telegram. Ctrl+C to stop.");
    try
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cts.Token);
    }
    catch (OperationCanceledException)
    {
        // Ctrl+C pressed.
    }
    return 0;
}

// --- Simulate mode (default): the whole dialog over a console chat. ---
const long chatId = 1001;

var demoServices = new ServiceCollection();
demoServices.AddLogging(logging => logging.AddConsole().SetMinimumLevel(LogLevel.Warning));
demoServices.AddTelegramDialog(_ => options);
await using var demoProvider = demoServices.BuildServiceProvider();

await FeedbackRunner.EnsureUserAsync(options, chatId);

var timeout = mode == "--simulate-timeout" ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(30);
var sessionId = await FeedbackRunner.StartAsync(demoProvider, chatId, timeout);
Console.WriteLine($"Feedback session {sessionId} started (mode {mode}).");
await Task.Delay(300);

await FeedbackRunner.PressButtonAsync(demoProvider, chatId, "rate5");
Console.WriteLine("(pressed rate5)");

if (mode != "--simulate-timeout")
{
    await Task.Delay(300);
    await FeedbackRunner.SendMessageAsync(demoProvider, chatId, "Loved it!");
}
else
{
    Console.WriteLine("(never comments — waiting for the feedback timeout...)");
}

using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var result = await FeedbackRunner.WaitForResultAsync(demoProvider, sessionId, waitCts.Token);
Console.WriteLine($"Result: {result}");
return 0;
