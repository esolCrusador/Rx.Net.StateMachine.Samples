using Microsoft.EntityFrameworkCore;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace TestingWorkflows.Tests;

/// <summary>
/// THE canonical Fast/Slow pattern every sample's tests copy:
/// <list type="bullet">
/// <item>one abstract class holding ALL facts and setup (via the harness);</item>
/// <item><c>Fast</c> nested subclass: builder returns EF InMemory options;</item>
/// <item><c>Slow</c> nested subclass: builder returns Testcontainers-PostgreSQL options;</item>
/// <item>[Trait("Category", …)] on the nested classes drives CI filtering.</item>
/// </list>
/// The facts never know which tier they are in.
/// </summary>
public abstract class SurveyTests : IAsyncLifetime
{
    protected const long ParticipantId = 7;

    private WorkflowTestHarness _harness = null!;

    protected WorkflowTestHarness Harness => _harness;

    /// <summary>The only tier-specific decision: which options the builder produces.</summary>
    protected abstract Task<DbContextOptions<SurveyDbContext>> CreateOptionsAsync();

    public async Task InitializeAsync()
    {
        _harness = await WorkflowTestHarness.CreateAsync(await CreateOptionsAsync(), ParticipantId);
    }

    public virtual async Task DisposeAsync()
    {
        await _harness.DisposeAsync();
    }

    private async Task<Guid> StartAsync()
    {
        var sessionId = await Harness.StartSurveyAsync(ParticipantId);
        // Let the start handling reach the first StopAndWait before feeding events.
        await Task.Delay(50);
        return sessionId;
    }

    [Fact]
    public async Task Answer_CompletesWithAnswerText()
    {
        var sessionId = await StartAsync();

        await Harness.AnswerAsync(ParticipantId, "Blue");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await Harness.WaitForResultAsync(sessionId, cts.Token);

        result.ShouldBe("answer:Blue");
        Harness.Chat.Messages.ShouldContain("What is your favorite color?");
        Harness.Chat.Messages.ShouldContain("Thanks!");
    }

    [Fact]
    public async Task EmptyAnswer_IsIgnored_ThenRealAnswerCompletes()
    {
        var sessionId = await StartAsync();

        // Whitespace-only messages are filtered by the matches predicate.
        await Harness.AnswerAsync(ParticipantId, "   ");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var act = async () => await Harness.WaitForResultAsync(sessionId, cts.Token);
        (await act.ShouldThrowAsync<TaskCanceledException>()).ShouldNotBeNull();

        await Harness.AnswerAsync(ParticipantId, "Green");

        using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await Harness.WaitForResultAsync(sessionId, cts2.Token);
        result.ShouldBe("answer:Green");
    }

    [Fact]
    public async Task Timeout_FiresWhenParticipantNeverAnswers()
    {
        var sessionId = await StartAsync();

        await Harness.Scheduler.AdvanceAsync(TimeSpan.FromSeconds(31));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await Harness.WaitForResultAsync(sessionId, cts.Token);

        result.ShouldBe("timeout");
        Harness.Chat.Messages.ShouldContain("Survey timed out.");
    }

    [Trait("Category", "Fast")]
    public sealed class Fast : SurveyTests
    {
        protected override Task<DbContextOptions<SurveyDbContext>> CreateOptionsAsync()
            => Task.FromResult(SurveyTestContextBuilder.Fast());
    }

    [Trait("Category", "Slow")]
    public sealed class Slow : SurveyTests
    {
        private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17")
            .WithDatabase("survey_slow")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        protected override async Task<DbContextOptions<SurveyDbContext>> CreateOptionsAsync()
        {
            await _container.StartAsync();
            return SurveyTestContextBuilder.Slow(_container.GetConnectionString());
        }

        public override async Task DisposeAsync()
        {
            await base.DisposeAsync();
            await _container.DisposeAsync();
        }
    }
}
