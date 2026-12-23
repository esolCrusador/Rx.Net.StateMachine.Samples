using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TestingWorkflows;

namespace TestingWorkflows.Tests;

/// <summary>
/// Per-test harness: builds a DI container wired with test doubles (manual
/// scheduler, recording chat), creates the schema, seeds the context row.
/// Tests then drive the workflow through the same <see cref="SurveyRunner"/>
/// entry points a real host would use — no mocking of the state machine itself.
/// </summary>
public sealed class WorkflowTestHarness : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    public ManualScheduleService Scheduler { get; }

    public RecordingChatService Chat { get; }

    private WorkflowTestHarness(ServiceProvider provider, ManualScheduleService scheduler, RecordingChatService chat)
    {
        _provider = provider;
        Scheduler = scheduler;
        Chat = chat;
    }

    public static async Task<WorkflowTestHarness> CreateAsync(DbContextOptions<SurveyDbContext> options, long participantId)
    {
        var scheduler = new ManualScheduleService();
        var chat = new RecordingChatService();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSurvey(_ => options, scheduler, chat);
        var provider = services.BuildServiceProvider();

        await using var db = new SurveyDbContext(options);
        await db.Database.EnsureCreatedAsync();
        await SurveyRunner.EnsureParticipantAsync(options, participantId);

        return new WorkflowTestHarness(provider, scheduler, chat);
    }

    public Task<Guid> StartSurveyAsync(long participantId, TimeSpan? timeout = null)
    {
        return SurveyRunner.StartAsync(_provider, new SurveyParameters
        {
            ParticipantId = participantId,
            Question = "What is your favorite color?",
            Timeout = timeout ?? TimeSpan.FromSeconds(30),
        });
    }

    public Task AnswerAsync(long participantId, string text)
        => SurveyRunner.SendMessageAsync(_provider, participantId, text);

    public Task<string?> WaitForResultAsync(Guid sessionId, CancellationToken cancellationToken = default)
        => SurveyRunner.WaitForResultAsync(_provider, sessionId, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
    }

    /// <summary>Test double for <see cref="IChatService"/> recording everything sent.</summary>
    public sealed class RecordingChatService : IChatService
    {
        public List<string> Messages { get; } = [];

        public Task SendAsync(long participantId, string text)
        {
            lock (Messages)
            {
                Messages.Add(text);
            }
            return Task.CompletedTask;
        }
    }
}
