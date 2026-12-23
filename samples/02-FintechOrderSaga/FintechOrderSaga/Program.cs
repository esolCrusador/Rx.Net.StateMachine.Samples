using FintechOrderSaga;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Demo modes:
//   (default)          successful payment (amount 250)
//   --decline          gateway declines (amount 5000 > limit 1000) -> compensation
//   --timeout          gateway never answers -> payment-timeout branch fires
//   --restart-demo     start, "restart the app" (new DI container, same database), finish
// Connection string: env ConnectionStrings__Orders, else the docker-compose default.

var mode = args.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal)) ?? "--success";
var connectionString =
    Environment.GetEnvironmentVariable("ConnectionStrings__Orders")
    ?? "Host=127.0.0.1;Port=15432;Database=rxsm_samples;Username=postgres;Password=postgres";

async Task<ServiceProvider> BuildProviderAsync()
{
    var services = new ServiceCollection();
    services.AddLogging(logging => logging.AddConsole().SetMinimumLevel(LogLevel.Warning));
    services.AddOrderSaga(connectionString);
    var provider = services.BuildServiceProvider();

    var options = new DbContextOptionsBuilder<OrderSagaDbContext>().UseNpgsql(connectionString).Options;
    await using (var db = new OrderSagaDbContext(options))
    {
        await db.Database.EnsureCreatedAsync();
    }
    await OrderRunner.EnsureAliceAsync(options);
    return provider;
}

if (mode == "--restart-demo")
{
    var parameters = OrderRunner.Order(250m, TimeSpan.FromSeconds(30));
    Guid sessionId;

    await using (var first = await BuildProviderAsync())
    {
        sessionId = await OrderRunner.StartOrderAsync(first, parameters);
        Console.WriteLine($"Order {parameters.OrderId} started, session {sessionId}.");
        await Task.Delay(TimeSpan.FromSeconds(1));
        Console.WriteLine("Simulating app restart: disposing the DI container (database has the session)...");
    }

    // A real deployment would recover the session id from its own order table;
    // here we simply keep the variable from phase 1.
    await using var second = await BuildProviderAsync();
    OrderRunner.WireDispatcher(second);

    // The gateway's in-memory timer died with phase 1. In production the payment
    // result arrives again via webhook/redelivery (or a durable scheduler — sample 11);
    // here we redeliver the external event explicitly.
    await OrderRunner.DeliverPaymentResultAsync(second,
        new PaymentResultReceived { OrderId = parameters.OrderId, Succeeded = true });
    Console.WriteLine("New container up, payment result redelivered. Waiting for the saga to finish from persisted state...");
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    var result = await OrderRunner.WaitForResultAsync(second, sessionId, cts.Token);
    Console.WriteLine($"Result after restart: {result}");
}
else
{
    await using var provider = await BuildProviderAsync();
    var amount = mode == "--decline" ? 5000m : 250m;
    var parameters = OrderRunner.Order(amount, mode == "--timeout" ? TimeSpan.FromSeconds(5) : null);
    if (mode == "--timeout")
        provider.GetRequiredService<FakePaymentGateway>().AutoComplete = false;

    var sessionId = await OrderRunner.StartOrderAsync(provider, parameters);
    Console.WriteLine($"Order {parameters.OrderId} started, session {sessionId} (mode {mode}). Waiting...");

    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    var result = await OrderRunner.WaitForResultAsync(provider, sessionId, cts.Token);
    Console.WriteLine($"Saga result: {result}");
}