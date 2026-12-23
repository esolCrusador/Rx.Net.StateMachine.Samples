using UserRegistrationDialog;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Scripted demo (no real Telegram here — see sample 05 for that):
//   (default)      Alice sends her name, presses an unrelated button (ignored), then Confirm
//   --timeout      Alice never confirms -> registration timeout fires
// Connection string: env ConnectionStrings__Registration, else the docker-compose default.

var mode = args.FirstOrDefault() ?? "--success";
var connectionString =
    Environment.GetEnvironmentVariable("ConnectionStrings__Registration")
    ?? "Host=127.0.0.1;Port=15432;Database=rxsm_registration;Username=postgres;Password=postgres";

var services = new ServiceCollection();
services.AddLogging(logging => logging.AddConsole().SetMinimumLevel(LogLevel.Warning));
services.AddRegistration(connectionString);
await using var provider = services.BuildServiceProvider();

const long chatId = 42;

var options = new DbContextOptionsBuilder<RegistrationDbContext>().UseNpgsql(connectionString).Options;
using (var db = new RegistrationDbContext(options))
{
    await db.Database.EnsureCreatedAsync();
}
await RegistrationRunner.EnsureChatUserAsync(options, chatId);
var timeout = mode == "--timeout" ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(60);
var sessionId = await RegistrationRunner.StartAsync(provider, chatId, timeout);
Console.WriteLine($"Registration session {sessionId} started.");

await RegistrationRunner.SendMessageAsync(provider, chatId, "Alice");
await Task.Delay(300);

if (mode != "--timeout")
{
    await RegistrationRunner.PressButtonAsync(provider, chatId, "restart");
    Console.WriteLine("(pressed 'restart' — ignored by the matches predicate)");
    await Task.Delay(300);
    await RegistrationRunner.PressButtonAsync(provider, chatId, "confirm");
}
else
{
    Console.WriteLine("(never confirms — waiting for the registration timeout...)");
}

using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var result = await RegistrationRunner.WaitForResultAsync(provider, sessionId, cts.Token);
Console.WriteLine($"Result: {result}");
