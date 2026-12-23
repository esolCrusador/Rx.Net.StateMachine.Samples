using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Testcontainers.PostgreSql;
using ParallelAndLoops;
using Xunit;

namespace ParallelAndLoops.Tests;

/// <summary>
/// The same facts run against EF InMemory (<c>Fast</c>) and real PostgreSQL
/// via Testcontainers (<c>Slow</c>) — only <see cref="CreateOptionsAsync"/> differs.
/// The manual scheduler makes every retry delay explicit and deterministic.
/// </summary>
public abstract class ReportPipelineTests : IAsyncLifetime
{
    protected const int ReportId = 7;

    private ServiceProvider _provider = null!;

    protected ManualSimpleScheduler Scheduler { get; private set; } = null!;
    protected FakePublisher Publisher { get; private set; } = null!;
    protected RecordingNotifier Notifier { get; private set; } = null!;

    protected abstract Task<DbContextOptions<ReportDbContext>> CreateOptionsAsync();

    public async Task InitializeAsync()
    {
        var options = await CreateOptionsAsync();

        Scheduler = new ManualSimpleScheduler();
        Publisher = new FakePublisher();
        Notifier = new RecordingNotifier();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddReportPipeline(_ => options, Scheduler, Publisher, Notifier);
        _provider = services.BuildServiceProvider();

        await using var db = new ReportDbContext(options);
        await db.Database.EnsureCreatedAsync();
        await ReportRunner.EnsureReportAsync(options, ReportId);
    }

    public virtual async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
    }

    private async Task<Guid> StartAsync()
    {
        var parameters = new ReportParameters
        {
            ReportId = ReportId,
            RetryDelay = TimeSpan.FromSeconds(1),
        };
        var sessionId = await ReportRunner.StartAsync(_provider, parameters);
        await Task.Delay(50);
        return sessionId;
    }

    private async Task DeliverAllSourcesAsync()
    {
        // Deliberately out of order.
        await ReportRunner.SourceReadyAsync(_provider, "warehouse");
        await ReportRunner.SourceReadyAsync(_provider, "crm");
        await ReportRunner.SourceReadyAsync(_provider, "billing");
    }

    [Fact]
    public async Task Approved_PublishesAfterRetries_WithExactlyThreeAttempts()
    {
        Publisher.FailFirstAttempts = 2;
        var sessionId = await StartAsync();
        await DeliverAllSourcesAsync();
        await ReportRunner.DecideAsync(_provider, ReportId, approved: true);

        // Attempt 1 already failed synchronously during approval handling.
        Publisher.Attempts.ShouldBe(1);

        await Scheduler.AdvanceAsync(TimeSpan.FromSeconds(1)); // attempt 2 fails
        Publisher.Attempts.ShouldBe(2);

        await Scheduler.AdvanceAsync(TimeSpan.FromSeconds(1)); // attempt 3 succeeds

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await ReportRunner.WaitForResultAsync(_provider, sessionId, cts.Token);

        result.ShouldBe("published:report 7 after 3 attempt(s)");
        Publisher.Attempts.ShouldBe(3);
        Notifier.Messages.ShouldContain(m => m.Contains("Please approve report 7"));
    }

    [Fact]
    public async Task Rejected_NeverPublishes()
    {
        var sessionId = await StartAsync();
        await DeliverAllSourcesAsync();
        await ReportRunner.DecideAsync(_provider, ReportId, approved: false);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await ReportRunner.WaitForResultAsync(_provider, sessionId, cts.Token);

        result.ShouldBe("rejected:report 7");
        Publisher.Attempts.ShouldBe(0);
    }

    [Fact]
    public async Task Exhausted_AfterMaxAttempts()
    {
        Publisher.FailFirstAttempts = int.MaxValue;
        var sessionId = await StartAsync();
        await DeliverAllSourcesAsync();
        await ReportRunner.DecideAsync(_provider, ReportId, approved: true);

        await Scheduler.AdvanceAsync(TimeSpan.FromSeconds(1));
        await Scheduler.AdvanceAsync(TimeSpan.FromSeconds(1));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await ReportRunner.WaitForResultAsync(_provider, sessionId, cts.Token);

        result.ShouldBe("failed:publish exhausted after 3 attempts");
        Publisher.Attempts.ShouldBe(3);
    }

    [Trait("Category", "Fast")]
    public sealed class Fast : ReportPipelineTests
    {
        protected override Task<DbContextOptions<ReportDbContext>> CreateOptionsAsync()
        {
            var name = $"report-fast-{Guid.NewGuid():N}";
            return Task.FromResult(new DbContextOptionsBuilder<ReportDbContext>()
                .UseInMemoryDatabase(name)
                .Options);
        }
    }

    [Trait("Category", "Slow")]
    public sealed class Slow : ReportPipelineTests
    {
        private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17")
            .WithDatabase("report_slow")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        protected override async Task<DbContextOptions<ReportDbContext>> CreateOptionsAsync()
        {
            await _container.StartAsync();
            return new DbContextOptionsBuilder<ReportDbContext>()
                .UseNpgsql(_container.GetConnectionString())
                .Options;
        }

        public override async Task DisposeAsync()
        {
            await base.DisposeAsync();
            await _container.DisposeAsync();
        }
    }

    /// <summary>Test double for <see cref="INotifier"/> recording everything sent.</summary>
    public sealed class RecordingNotifier : INotifier
    {
        public List<string> Messages { get; } = [];

        public Task SendAsync(string text)
        {
            lock (Messages)
            {
                Messages.Add(text);
            }
            return Task.CompletedTask;
        }
    }
}
