using RabbitMqIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Demo against a real broker (docker compose up -d rabbitmq postgres):
//   (default)   payment.result published to the broker -> consumer -> saga completes (paid)
//   --decline   payment.result with Succeeded=false    -> saga fails, publishes order.failed
//   --timeout   no payment.result at all               -> scheduler timeout fires
// RabbitMQ: env RABBITMQ_HOST/RABBITMQ_PORT/RABBITMQ_USER/RABBITMQ_PASSWORD
//           (defaults 127.0.0.1:25672 guest/guest — see docker-compose.yaml)
// Postgres: env ConnectionStrings__Orders, else the docker-compose default.

var mode = args.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal)) ?? "--success";
var connectionString =
    Environment.GetEnvironmentVariable("ConnectionStrings__Orders")
    ?? "Host=127.0.0.1;Port=15432;Database=rxsm_rabbit_orders;Username=postgres;Password=postgres";
var rabbitOptions = new RabbitMqOptions(
    Host: Environment.GetEnvironmentVariable("RABBITMQ_HOST") ?? "127.0.0.1",
    Port: int.TryParse(Environment.GetEnvironmentVariable("RABBITMQ_PORT"), out var port) ? port : 25672,
    UserName: Environment.GetEnvironmentVariable("RABBITMQ_USER") ?? "guest",
    Password: Environment.GetEnvironmentVariable("RABBITMQ_PASSWORD") ?? "guest");

using var loggerFactory = LoggerFactory.Create(logging =>
    logging.AddConsole().SetMinimumLevel(LogLevel.Warning));

var queue = new RabbitMqMessageQueueAdapter(
    rabbitOptions,
    loggerFactory.CreateLogger<RabbitMqMessageQueueAdapter>());

var options = new DbContextOptionsBuilder<OrderDbContext>().UseNpgsql(connectionString).Options;

var services = new ServiceCollection();
services.AddLogging(logging => logging.AddConsole().SetMinimumLevel(LogLevel.Warning));
services.AddRabbitOrderSaga(_ => options, queue);
await using var provider = services.BuildServiceProvider();

using (var db = new OrderDbContext(options))
{
    await db.Database.EnsureCreatedAsync();
}

var orderId = Guid.NewGuid();
var amount = mode == "--decline" ? 5000m : 250m;
await RabbitOrderRunner.EnsureOrderAsync(options, orderId, amount);

// Consumer first: payment.result messages become HandleEvent calls.
await queue.StartConsumingPaymentResultsAsync(
    paymentResult => RabbitOrderRunner.DeliverPaymentResultAsync(provider, paymentResult));

var parameters = new OrderParameters
{
    OrderId = orderId,
    Amount = amount,
    PaymentTimeout = mode == "--timeout" ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(30),
};
var sessionId = await RabbitOrderRunner.StartAsync(provider, parameters);
Console.WriteLine($"Order {orderId} started, session {sessionId} (mode {mode}).");

if (mode != "--timeout")
{
    await Task.Delay(600);
    // The "payment service": publishes its result to the broker like a real producer would.
    await queue.PublishAsync("payment.result", new PaymentResultReceived
    {
        OrderId = orderId,
        Succeeded = mode != "--decline",
        Reason = mode == "--decline" ? "card declined" : null,
    });
    Console.WriteLine("Published payment.result to the broker.");
}

using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var result = await RabbitOrderRunner.WaitForResultAsync(provider, sessionId, cts.Token);
Console.WriteLine($"Saga result: {result}");
Console.WriteLine("Check the broker queues (management UI on host port 35672) for rxsm.events traffic.");

await queue.DisposeAsync();
return 0;
