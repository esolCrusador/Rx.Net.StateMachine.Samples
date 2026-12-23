using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using RabbitMqIntegration;
using Xunit;

namespace RabbitMqIntegration.Tests;

/// <summary>
/// Same facts in both tiers: <c>Fast</c> delivers payment results directly
/// to <c>HandleEvent</c> with a recording adapter; <c>Slow</c> publishes them
/// to a real RabbitMQ container and lets the adapter's consumer deliver —
/// the paid fact can only pass if the whole broker round-trip works.
/// </summary>
public abstract class RabbitOrderTests : IAsyncLifetime
{
    private ServiceProvider _provider = null!;
    private DbContextOptions<OrderDbContext> _options = null!;

    protected IServiceProvider Provider => _provider;
    protected ManualSimpleScheduler Scheduler { get; private set; } = null!;

    protected abstract Task<DbContextOptions<OrderDbContext>> CreateOptionsAsync();
    protected abstract IMessageQueueAdapter CreateInnerAdapter();
    protected abstract Task DeliverPaymentResultAsync(PaymentResultReceived paymentResult);

    /// <summary>Routing keys flushed by the workflow, when the tier can observe them (Fast).</summary>
    protected virtual IReadOnlyList<string>? PublishedRoutingKeys => null;

    public virtual async Task InitializeAsync()
    {
        _options = await CreateOptionsAsync();
        Scheduler = new ManualSimpleScheduler();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRabbitOrderSaga(_ => _options, CreateInnerAdapter(), Scheduler);
        _provider = services.BuildServiceProvider();

        await using var db = new OrderDbContext(_options);
        await db.Database.EnsureCreatedAsync();
    }

    public virtual async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
    }

    private async Task<(Guid OrderId, Guid SessionId)> StartOrderAsync()
    {
        var orderId = Guid.NewGuid();
        await RabbitOrderRunner.EnsureOrderAsync(_options, orderId, 250m);

        var sessionId = await RabbitOrderRunner.StartAsync(_provider, new OrderParameters
        {
            OrderId = orderId,
            Amount = 250m,
        });
        await Task.Delay(50);
        return (orderId, sessionId);
    }

    [Fact]
    public async Task Paid_CompletesAndPublishesOrderCompleted()
    {
        var (orderId, sessionId) = await StartOrderAsync();

        await DeliverPaymentResultAsync(new PaymentResultReceived { OrderId = orderId, Succeeded = true });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var result = await RabbitOrderRunner.WaitForResultAsync(_provider, sessionId, cts.Token);

        result.ShouldBe($"paid:{orderId}");
        PublishedRoutingKeys?.ShouldContain("order.created");
        PublishedRoutingKeys?.ShouldContain("order.completed");
    }

    [Fact]
    public async Task Declined_FailsAndPublishesOrderFailed()
    {
        var (orderId, sessionId) = await StartOrderAsync();

        await DeliverPaymentResultAsync(new PaymentResultReceived
        {
            OrderId = orderId,
            Succeeded = false,
            Reason = "card declined",
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var result = await RabbitOrderRunner.WaitForResultAsync(_provider, sessionId, cts.Token);

        result.ShouldBe("failed:card declined");
        PublishedRoutingKeys?.ShouldContain("order.failed");
    }

    [Fact]
    public async Task Timeout_FailsAndPublishesOrderFailed()
    {
        var (orderId, sessionId) = await StartOrderAsync();

        await Scheduler.AdvanceAsync(TimeSpan.FromSeconds(31));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var result = await RabbitOrderRunner.WaitForResultAsync(_provider, sessionId, cts.Token);

        result.ShouldBe($"failed:payment timeout for order {orderId}");
        PublishedRoutingKeys?.ShouldContain("order.failed");
    }

    [Trait("Category", "Fast")]
    public sealed class Fast : RabbitOrderTests
    {
        private readonly RecordingMessageQueueAdapter _recording = new();

        protected override IReadOnlyList<string>? PublishedRoutingKeys
            => _recording.Published.Select(p => p.RoutingKey).ToList();

        protected override Task<DbContextOptions<OrderDbContext>> CreateOptionsAsync()
        {
            return Task.FromResult(new DbContextOptionsBuilder<OrderDbContext>()
                .UseInMemoryDatabase($"rabbit-fast-{Guid.NewGuid():N}")
                .Options);
        }

        protected override IMessageQueueAdapter CreateInnerAdapter() => _recording;

        protected override Task DeliverPaymentResultAsync(PaymentResultReceived paymentResult)
            => RabbitOrderRunner.DeliverPaymentResultAsync(Provider, paymentResult);
    }

    [Trait("Category", "Slow")]
    public sealed class Slow : RabbitOrderTests
    {
        private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17")
            .WithDatabase("rabbit_slow")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:4-management")
            .Build();

        private RabbitMqMessageQueueAdapter _adapter = null!;

        public override async Task InitializeAsync()
        {
            await _postgres.StartAsync();
            await _rabbit.StartAsync();

            var uri = new Uri(_rabbit.GetConnectionString());
            var (user, password) = ParseCredentials(uri);
            _adapter = new RabbitMqMessageQueueAdapter(
                new RabbitMqOptions(uri.Host, uri.Port, user, password),
                NullLogger<RabbitMqMessageQueueAdapter>.Instance);

            await base.InitializeAsync();

            await _adapter.StartConsumingPaymentResultsAsync(
                paymentResult => RabbitOrderRunner.DeliverPaymentResultAsync(Provider, paymentResult));
        }

        protected override Task<DbContextOptions<OrderDbContext>> CreateOptionsAsync()
            => Task.FromResult(new DbContextOptionsBuilder<OrderDbContext>()
                .UseNpgsql(_postgres.GetConnectionString())
                .Options);

        protected override IMessageQueueAdapter CreateInnerAdapter() => _adapter;

        protected override Task DeliverPaymentResultAsync(PaymentResultReceived paymentResult)
            => _adapter.PublishAsync("payment.result", paymentResult);

        public override async Task DisposeAsync()
        {
            await base.DisposeAsync();
            await _adapter.DisposeAsync();
            await _rabbit.DisposeAsync();
            await _postgres.DisposeAsync();
        }

        private static (string User, string Password) ParseCredentials(Uri uri)
        {
            var parts = (uri.UserInfo ?? "guest:guest").Split(':', 2);
            return (parts[0], parts.Length > 1 ? parts[1] : "guest");
        }
    }
}
