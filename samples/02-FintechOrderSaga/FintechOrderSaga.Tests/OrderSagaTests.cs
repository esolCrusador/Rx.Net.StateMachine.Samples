using FintechOrderSaga;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rx.Net.StateMachine.Events;
using Rx.Net.StateMachine.Persistance;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace FintechOrderSaga.Tests;

/// <summary>
/// The same saga tests run twice: <see cref="Fast"/> on EF InMemory (logic only, no Docker)
/// and <see cref="Slow"/> on a real PostgreSQL container (xmin optimistic concurrency included).
/// Only the options factory differs — exactly the pattern from the library's own test suite.
/// </summary>
public abstract class OrderSagaTests : IAsyncLifetime
{
    private ServiceProvider _provider = null!;

    protected ManualSagaScheduler Scheduler { get; private set; } = null!;
    protected InventoryService Inventory { get; private set; } = null!;
    protected FakePaymentGateway Gateway { get; private set; } = null!;
    protected WorkflowManager<ShopperContext> Manager { get; private set; } = null!;

    protected abstract Task<DbContextOptions<OrderSagaDbContext>> CreateOptionsAsync();

    public async Task InitializeAsync()
    {
        var options = await CreateOptionsAsync();

        Scheduler = new ManualSagaScheduler();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOrderSaga(_ => options, Scheduler);
        _provider = services.BuildServiceProvider();

        Inventory = _provider.GetRequiredService<InventoryService>();
        Gateway = _provider.GetRequiredService<FakePaymentGateway>();
        Manager = _provider.GetRequiredService<WorkflowManager<ShopperContext>>();

        await using var db = new OrderSagaDbContext(options);
        await db.Database.EnsureCreatedAsync();
        await OrderRunner.EnsureAliceAsync(options);
    }

    public virtual async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
    }

    [Trait("Category", "Fast")]
    public sealed class Fast : OrderSagaTests
    {
        private readonly string _databaseName = $"orders-fast-{Guid.NewGuid():N}";

        protected override Task<DbContextOptions<OrderSagaDbContext>> CreateOptionsAsync() =>
            Task.FromResult(new DbContextOptionsBuilder<OrderSagaDbContext>()
                .UseInMemoryDatabase(_databaseName)
                .Options);
    }

    [Trait("Category", "Slow")]
    public sealed class Slow : OrderSagaTests
    {
        private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17")
            .WithDatabase("orders_slow")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        protected override async Task<DbContextOptions<OrderSagaDbContext>> CreateOptionsAsync()
        {
            await _container.StartAsync();
            return new DbContextOptionsBuilder<OrderSagaDbContext>()
                .UseNpgsql(_container.GetConnectionString())
                .Options;
        }

        public override async Task DisposeAsync()
        {
            await base.DisposeAsync();
            await _container.DisposeAsync();
        }

        /// <summary>
        /// Concurrency hammer (Slow only — needs real row-version conflicts):
            /// 16 parallel duplicate payment events for one order must charge exactly once.
        /// </summary>
        [Fact]
        public async Task ConcurrencyHammer_DuplicatePayments_ChargeExactlyOnce()
        {
            var (sessionId, parameters) = await StartOrderAsync(amount: 250m);

            await Task.WhenAll(Enumerable.Range(0, 16).Select(_ =>
                Manager.HandleEvent(new PaymentResultReceived
                {
                    OrderId = parameters.OrderId,
                    Succeeded = true,
                }, null, CancellationToken.None)));

            var result = await WaitForResultAsync(sessionId);
            result.ShouldStartWith("paid:");
            Gateway.ChargeCount.ShouldBe(1);
            Inventory.ReservedCount.ShouldBe(1);
            Inventory.ReleasedCount.ShouldBe(0);
        }
    }

    protected async Task<(Guid SessionId, OrderParameters Parameters)> StartOrderAsync(
        decimal amount,
        bool paymentAutoComplete = true)
    {
        Gateway.AutoComplete = paymentAutoComplete;
        var parameters = OrderRunner.Order(amount, TimeSpan.FromSeconds(30));
        var sessionId = await OrderRunner.StartOrderAsync(_provider, parameters);
        return (sessionId, parameters);
    }

    protected async Task<string?> WaitForResultAsync(Guid sessionId)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        return await Manager.GetResult(sessionId, cts.Token);
    }

    [Fact]
    public async Task Success_PaymentCompletes_OrderPaid()
    {
        var (sessionId, parameters) = await StartOrderAsync(250m);

        await Scheduler.AdvanceAsync(TimeSpan.FromSeconds(3)); // gateway answers after 2s

        var result = await WaitForResultAsync(sessionId);
        result.ShouldBe($"paid:{parameters.OrderId}");
        Gateway.ChargeCount.ShouldBe(1);
        Inventory.ReservedCount.ShouldBe(1);
        Inventory.ReleasedCount.ShouldBe(0);
    }

    [Fact]
    public async Task Declined_Payment_ReleasesStock()
    {
        var (sessionId, _) = await StartOrderAsync(5000m); // above the fake gateway limit

        await Scheduler.AdvanceAsync(TimeSpan.FromSeconds(3));

        var result = await WaitForResultAsync(sessionId);
        result.ShouldStartWith("failed:");
        Inventory.ReservedCount.ShouldBe(1);
        Inventory.ReleasedCount.ShouldBe(1);
    }

    [Fact]
    public async Task Timeout_ReleasesStock()
    {
        var (sessionId, _) = await StartOrderAsync(250m, paymentAutoComplete: false);

        await Scheduler.AdvanceAsync(TimeSpan.FromSeconds(31));

        var result = await WaitForResultAsync(sessionId);
        result.ShouldStartWith("failed:payment timeout");
        Inventory.ReleasedCount.ShouldBe(1);
    }

    [Fact]
    public async Task Cancel_ReleasesStock()
    {
        var (sessionId, _) = await StartOrderAsync(250m);

        await Manager.CancelSession(sessionId, CancellationReason.Expired, CancellationToken.None);

        var result = await WaitForResultAsync(sessionId);
        result.ShouldStartWith("cancelled:");
        Inventory.ReleasedCount.ShouldBe(1);
    }
}
