using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Testcontainers.PostgreSql;
using UserRegistrationDialog;
using Xunit;

namespace UserRegistrationDialog.Tests;

/// <summary>
/// The same facts run against EF InMemory (<c>Fast</c>) and real PostgreSQL
/// via Testcontainers (<c>Slow</c>) — only <see cref="CreateOptionsAsync"/> differs.
/// </summary>
public abstract class RegistrationTests : IAsyncLifetime
{
    protected const long ChatId = 42;

    private ServiceProvider _provider = null!;

    protected ManualScheduleService Scheduler { get; private set; } = null!;
    protected RecordingChatService Chat { get; private set; } = null!;

    protected abstract Task<DbContextOptions<RegistrationDbContext>> CreateOptionsAsync();

    public async Task InitializeAsync()
    {
        var options = await CreateOptionsAsync();

        Scheduler = new ManualScheduleService();
        Chat = new RecordingChatService();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRegistration(_ => options, Scheduler, Chat);
        _provider = services.BuildServiceProvider();

        await using var db = new RegistrationDbContext(options);
        await db.Database.EnsureCreatedAsync();
        await RegistrationRunner.EnsureChatUserAsync(options, ChatId);
    }

    public virtual async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
    }

    private async Task<Guid> StartAsync(TimeSpan? timeout = null)
    {
        var sessionId = await RegistrationRunner.StartAsync(_provider, ChatId, timeout);
        // Let the start handling reach the first StopAndWait before feeding events.
        await Task.Delay(50);
        return sessionId;
    }

    [Fact]
    public async Task Success_AfterNameAndConfirm()
    {
        var sessionId = await StartAsync();

        await RegistrationRunner.SendMessageAsync(_provider, ChatId, "Alice");
        await RegistrationRunner.PressButtonAsync(_provider, ChatId, "confirm");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await RegistrationRunner.WaitForResultAsync(_provider, sessionId, cts.Token);

        result.ShouldBe("registered:Alice");
        Chat.Messages.ShouldContain("Hello! Please enter your name:");
        Chat.Messages.ShouldContain("Welcome, Alice!");
    }

    [Fact]
    public async Task UnrelatedButton_IsIgnored_ThenConfirmWorks()
    {
        var sessionId = await StartAsync();

        await RegistrationRunner.SendMessageAsync(_provider, ChatId, "Bob");
        await RegistrationRunner.PressButtonAsync(_provider, ChatId, "restart");
        await RegistrationRunner.PressButtonAsync(_provider, ChatId, "restart");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var act = async () => await RegistrationRunner.WaitForResultAsync(_provider, sessionId, cts.Token);
        (await act.ShouldThrowAsync<TaskCanceledException>()).ShouldNotBeNull();

        await RegistrationRunner.PressButtonAsync(_provider, ChatId, "confirm");

        using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await RegistrationRunner.WaitForResultAsync(_provider, sessionId, cts2.Token);
        result.ShouldBe("registered:Bob");
    }

    [Fact]
    public async Task Timeout_WhenUserNeverConfirms()
    {
        var sessionId = await StartAsync(TimeSpan.FromSeconds(30));

        await RegistrationRunner.SendMessageAsync(_provider, ChatId, "Carol");
        await Scheduler.AdvanceAsync(TimeSpan.FromSeconds(31));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await RegistrationRunner.WaitForResultAsync(_provider, sessionId, cts.Token);

        result.ShouldBe("timeout");
        Chat.Messages.ShouldContain("Registration timed out. Send /start to try again.");
    }

    [Trait("Category", "Fast")]
    public sealed class Fast : RegistrationTests
    {
        protected override Task<DbContextOptions<RegistrationDbContext>> CreateOptionsAsync()
        {
            var name = $"registration-fast-{Guid.NewGuid():N}";
            return Task.FromResult(new DbContextOptionsBuilder<RegistrationDbContext>()
                .UseInMemoryDatabase(name)
                .Options);
        }
    }

    [Trait("Category", "Slow")]
    public sealed class Slow : RegistrationTests
    {
        private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17")
            .WithDatabase("registration_slow")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        protected override async Task<DbContextOptions<RegistrationDbContext>> CreateOptionsAsync()
        {
            await _container.StartAsync();
            return new DbContextOptionsBuilder<RegistrationDbContext>()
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
