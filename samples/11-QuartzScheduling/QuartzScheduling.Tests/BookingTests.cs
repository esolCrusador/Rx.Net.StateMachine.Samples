using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Quartz;
using Shouldly;
using Testcontainers.PostgreSql;
using QuartzScheduling;
using Xunit;

namespace QuartzScheduling.Tests;

/// <summary>
/// Same facts in both tiers against a real Quartz scheduler:
/// <c>Fast</c> = RAMJobStore + EF InMemory (cron every second, a few real
/// seconds per fact); <c>Slow</c> = AdoJobStore on Testcontainers PostgreSQL
/// plus the persistent-only facts (host restart survival, trigger cleanup
/// asserted directly in QRTZ_TRIGGERS).
/// </summary>
public abstract class BookingTests : IAsyncLifetime
{
    private ServiceProvider _provider = null!;
    private IScheduler _scheduler = null!;
    private DbContextOptions<BookingDbContext> _options = null!;

    protected RecordingNotificationSink Notifications { get; } = new();

    protected IServiceProvider Provider => _provider;

    protected abstract Task<DbContextOptions<BookingDbContext>> CreateOptionsAsync();

    protected abstract Task<IScheduler> CreateQuartzSchedulerAsync(MutableServiceProviderJobFactory jobFactory);

    /// <summary>Non-null only in the persistent tier: same DB as the session tables.</summary>
    protected virtual string? PersistentConnectionString => null;

    public virtual async Task InitializeAsync()
    {
        _options = await CreateOptionsAsync();

        // EF first, Quartz schema second: EnsureCreated() no-ops once *any*
        // tables exist, so creating QRTZ_* first would skip the EF tables.
        await using var db = new BookingDbContext(_options);
        await db.Database.EnsureCreatedAsync();

        if (PersistentConnectionString is not null)
        {
            await QuartzSchema.EnsureCreatedAsync(PersistentConnectionString);
        }

        await StartHostAsync();
    }

    public virtual async Task DisposeAsync()
    {
        await _scheduler.Shutdown();
        await _provider.DisposeAsync();
    }

    /// <summary>(Re)creates scheduler + DI container. Used at init and by the restart fact.</summary>
    protected async Task StartHostAsync()
    {
        var jobFactory = new MutableServiceProviderJobFactory();
        _scheduler = await CreateQuartzSchedulerAsync(jobFactory);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBookingSaga(_ => _options, _scheduler, Notifications);
        _provider = services.BuildServiceProvider();

        jobFactory.Provider = _provider;
        BookingRunner.WireDeliveryHub(_provider);
        await _scheduler.Start();
    }

    /// <summary>Simulates a process restart: scheduler + container die, database stays.</summary>
    protected async Task RestartHostAsync()
    {
        await _scheduler.Shutdown();
        await _provider.DisposeAsync();
        await StartHostAsync();
    }

    protected async Task<(long BookingId, Guid SessionId)> StartBookingAsync(
        TimeSpan deadlineDelay,
        string cronExpression,
        int maxReminders,
        string title = "Booking")
    {
        var bookingId = Random.Shared.NextInt64(1, 1_000_000_000_000);
        await BookingRunner.EnsureBookingAsync(_options, bookingId, title);

        var sessionId = await BookingRunner.StartAsync(Provider, new BookingParameters
        {
            BookingId = bookingId,
            Title = title,
            DeadlineDelay = deadlineDelay,
            ReminderCronExpression = cronExpression,
            MaxReminders = maxReminders,
        });
        return (bookingId, sessionId);
    }

    protected async Task WaitForRemindersAsync(int count, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow.Add(timeout ?? TimeSpan.FromSeconds(30));
        while (Notifications.Messages.Count(m => m.StartsWith("Reminder #", StringComparison.Ordinal)) < count
               && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }
    }

    protected async Task<string?> WaitForResultAsync(Guid sessionId)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await BookingRunner.WaitForResultAsync(Provider, sessionId, cts.Token);
    }

    protected async Task<long> CountBookingTriggersAsync(long bookingId)
    {
        var connectionString = PersistentConnectionString
            ?? throw new InvalidOperationException("Trigger counting needs the persistent tier.");

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM qrtz_triggers WHERE trigger_group = 'bookings' AND trigger_name IN ('deadline-' || $1, 'reminder-' || $1)",
            connection);
        command.Parameters.AddWithValue(bookingId);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Confirmed_AfterReminders_CompletesConfirmed()
    {
        var (bookingId, sessionId) = await StartBookingAsync(
            TimeSpan.FromSeconds(60), "0/1 * * * * ?", maxReminders: 10);

        await WaitForRemindersAsync(2);
        Notifications.Messages.Count(m => m.StartsWith("Reminder #", StringComparison.Ordinal))
            .ShouldBeGreaterThanOrEqualTo(2);

        await BookingRunner.DeliverConfirmedAsync(Provider, bookingId);

        var result = await WaitForResultAsync(sessionId);
        result.ShouldBe($"confirmed:{bookingId}");
        Notifications.Messages[0].ShouldContain("confirmed");
    }

    [Fact]
    public async Task RemindersExhausted_CompletesExpired()
    {
        var (bookingId, sessionId) = await StartBookingAsync(
            TimeSpan.FromSeconds(60), "0/1 * * * * ?", maxReminders: 2);

        var result = await WaitForResultAsync(sessionId);

        result.ShouldBe($"expired:{bookingId}:reminders-2");
    }

    [Fact]
    public async Task DeadlineReached_CompletesExpired()
    {
        var (bookingId, sessionId) = await StartBookingAsync(
            TimeSpan.FromSeconds(2), "0 0 12 * * ?", maxReminders: 10);

        var result = await WaitForResultAsync(sessionId);

        result.ShouldBe($"expired:{bookingId}:deadline");
    }

    [Trait("Category", "Fast")]
    public sealed class Fast : BookingTests
    {
        protected override Task<DbContextOptions<BookingDbContext>> CreateOptionsAsync()
        {
            return Task.FromResult(new DbContextOptionsBuilder<BookingDbContext>()
                .UseInMemoryDatabase($"quartz-fast-{Guid.NewGuid():N}")
                .Options);
        }

        protected override Task<IScheduler> CreateQuartzSchedulerAsync(MutableServiceProviderJobFactory jobFactory)
            => BookingQuartzSchedulerFactory.CreateAsync(jobFactory, persistentConnectionString: null);
    }

    [Trait("Category", "Slow")]
    public sealed class Slow : BookingTests
    {
        private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17")
            .WithDatabase("quartz_slow")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        protected override string? PersistentConnectionString => _postgres.GetConnectionString();

        public override async Task InitializeAsync()
        {
            await _postgres.StartAsync();
            await base.InitializeAsync();
        }

        public override async Task DisposeAsync()
        {
            await base.DisposeAsync();
            await _postgres.DisposeAsync();
        }

        protected override Task<DbContextOptions<BookingDbContext>> CreateOptionsAsync()
            => Task.FromResult(new DbContextOptionsBuilder<BookingDbContext>()
                .UseNpgsql(_postgres.GetConnectionString())
                .Options);

        protected override Task<IScheduler> CreateQuartzSchedulerAsync(MutableServiceProviderJobFactory jobFactory)
            => BookingQuartzSchedulerFactory.CreateAsync(jobFactory, _postgres.GetConnectionString());

        /// <summary>
        /// The headline promise of AdoJobStore: kill scheduler + container,
        /// come back with fresh ones against the same database — the cron
        /// trigger resumes firing into the resumed workflow, and the user can
        /// still confirm.
        /// </summary>
        [Fact]
        public async Task Restart_RemindersContinueAndConfirmStillCompletes()
        {
            var (bookingId, sessionId) = await StartBookingAsync(
                TimeSpan.FromSeconds(120), "0/1 * * * * ?", maxReminders: 20);

            await WaitForRemindersAsync(1);
            var remindersBeforeRestart =
                Notifications.Messages.Count(m => m.StartsWith("Reminder #", StringComparison.Ordinal));

            await RestartHostAsync();

            await WaitForRemindersAsync(remindersBeforeRestart + 1);
            Notifications.Messages.Count(m => m.StartsWith("Reminder #", StringComparison.Ordinal))
                .ShouldBeGreaterThan(remindersBeforeRestart);

            await BookingRunner.DeliverConfirmedAsync(Provider, bookingId);

            var result = await WaitForResultAsync(sessionId);
            result.ShouldBe($"confirmed:{bookingId}");
        }

        /// <summary>
        /// Cleanup contract, asserted in the store itself: after the workflow
        /// completes (here via reminder exhaustion — the path that used to
        /// race the job's self-reschedule), no triggers remain for the booking.
        /// </summary>
        [Fact]
        public async Task Triggers_CleanedUp_AfterReminderExhaustion()
        {
            var (bookingId, sessionId) = await StartBookingAsync(
                TimeSpan.FromSeconds(60), "0/1 * * * * ?", maxReminders: 2);

            var result = await WaitForResultAsync(sessionId);
            result.ShouldBe($"expired:{bookingId}:reminders-2");

            var deadline = DateTime.UtcNow.AddSeconds(10);
            var remaining = await CountBookingTriggersAsync(bookingId);
            while (remaining > 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(200);
                remaining = await CountBookingTriggersAsync(bookingId);
            }

            remaining.ShouldBe(0);
        }
    }
}
