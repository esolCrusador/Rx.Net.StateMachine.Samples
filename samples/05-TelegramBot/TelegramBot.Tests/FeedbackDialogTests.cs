using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Testcontainers.PostgreSql;
using TelegramBot;
using Xunit;

namespace TelegramBot.Tests;

/// <summary>
/// Workflow-level tests (the Telegram transport itself is a thin adapter —
/// see <c>TelegramPollingAdapter</c>): the same facts run against EF InMemory
/// (<c>Fast</c>) and real PostgreSQL via Testcontainers (<c>Slow</c>).
/// </summary>
public abstract class FeedbackDialogTests : IAsyncLifetime
{
    protected const long ChatId = 1001;

    private ServiceProvider _provider = null!;

    protected ManualScheduleService Scheduler { get; private set; } = null!;
    protected RecordingChatService Chat { get; private set; } = null!;

    protected abstract Task<DbContextOptions<TelegramDialogDbContext>> CreateOptionsAsync();

    public async Task InitializeAsync()
    {
        var options = await CreateOptionsAsync();

        Scheduler = new ManualScheduleService();
        Chat = new RecordingChatService();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTelegramDialog(_ => options, Scheduler, Chat);
        _provider = services.BuildServiceProvider();

        await using var db = new TelegramDialogDbContext(options);
        await db.Database.EnsureCreatedAsync();
        await FeedbackRunner.EnsureUserAsync(options, ChatId);
    }

    public virtual async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
    }

    private async Task<Guid> StartAsync()
    {
        var sessionId = await FeedbackRunner.StartAsync(_provider, ChatId, TimeSpan.FromSeconds(30));
        await Task.Delay(50);
        return sessionId;
    }

    [Fact]
    public async Task RateAndComment_CompletesWithFeedback()
    {
        var sessionId = await StartAsync();

        await FeedbackRunner.PressButtonAsync(_provider, ChatId, "rate4");
        await FeedbackRunner.SendMessageAsync(_provider, ChatId, "Pretty good");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await FeedbackRunner.WaitForResultAsync(_provider, sessionId, cts.Token);

        result.ShouldBe("feedback:4:Pretty good");
        Chat.Messages.ShouldContain("Feedback saved. Thank you!");
    }

    [Fact]
    public async Task SkipComment_CompletesWithSkipped()
    {
        var sessionId = await StartAsync();

        await FeedbackRunner.PressButtonAsync(_provider, ChatId, "rate5");
        await FeedbackRunner.SendMessageAsync(_provider, ChatId, "/skip");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await FeedbackRunner.WaitForResultAsync(_provider, sessionId, cts.Token);

        result.ShouldBe("feedback:5:skipped");
    }

    [Fact]
    public async Task Timeout_WhenNoCommentArrives()
    {
        var sessionId = await StartAsync();

        await FeedbackRunner.PressButtonAsync(_provider, ChatId, "rate2");
        await Scheduler.AdvanceAsync(TimeSpan.FromSeconds(31));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await FeedbackRunner.WaitForResultAsync(_provider, sessionId, cts.Token);

        result.ShouldBe("timeout");
        Chat.Messages.ShouldContain("Feedback timed out.");
    }

    [Trait("Category", "Fast")]
    public sealed class Fast : FeedbackDialogTests
    {
        protected override Task<DbContextOptions<TelegramDialogDbContext>> CreateOptionsAsync()
        {
            var name = $"telegram-fast-{Guid.NewGuid():N}";
            return Task.FromResult(new DbContextOptionsBuilder<TelegramDialogDbContext>()
                .UseInMemoryDatabase(name)
                .Options);
        }
    }

    [Trait("Category", "Slow")]
    public sealed class Slow : FeedbackDialogTests
    {
        private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17")
            .WithDatabase("telegram_slow")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        protected override async Task<DbContextOptions<TelegramDialogDbContext>> CreateOptionsAsync()
        {
            await _container.StartAsync();
            return new DbContextOptionsBuilder<TelegramDialogDbContext>()
                .UseNpgsql(_container.GetConnectionString())
                .Options;
        }

        public override async Task DisposeAsync()
        {
            await base.DisposeAsync();
            await _container.DisposeAsync();
        }
    }

    /// <summary>Test double for <see cref="IChatService"/> recording everything sent.</summary>
    public sealed class RecordingChatService : IChatService
    {
        public List<string> Messages { get; } = [];

        public Task SendAsync(long chatId, string text)
        {
            lock (Messages)
            {
                Messages.Add(text);
            }
            return Task.CompletedTask;
        }

        public Task SendButtonsAsync(long chatId, string text, IReadOnlyCollection<(string Command, string Label)> buttons)
        {
            lock (Messages)
            {
                Messages.Add(text);
            }
            return Task.CompletedTask;
        }
    }
}
