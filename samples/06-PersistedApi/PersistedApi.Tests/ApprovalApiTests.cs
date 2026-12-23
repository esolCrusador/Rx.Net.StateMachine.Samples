using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Testcontainers.PostgreSql;
using PersistedApi;
using Xunit;

namespace PersistedApi.Tests;

/// <summary>
/// HTTP-level tests over <c>WebApplicationFactory</c>: the same facts run
/// against EF InMemory (<c>Fast</c>) and real PostgreSQL via Testcontainers
/// (<c>Slow</c>). Only the factory's service swaps differ.
/// </summary>
public abstract class ApprovalApiTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    protected ManualScheduleService Scheduler { get; private set; } = null!;
    protected RecordingNotifications Notifications { get; private set; } = null!;

    protected abstract WebApplicationFactory<Program> CreateFactory(
        ManualScheduleService scheduler, RecordingNotifications notifications);

    public virtual async Task InitializeAsync()
    {
        Scheduler = new ManualScheduleService();
        Notifications = new RecordingNotifications();
        _factory = CreateFactory(Scheduler, Notifications);
        _client = _factory.CreateClient();
        await Task.CompletedTask;
    }

    public virtual async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<Guid> StartSessionAsync(long requestId, int timeoutSeconds = 60)
    {
        var response = await _client.PostAsJsonAsync("/api/sessions", new
        {
            requestId,
            title = "Test request",
            amount = 100m,
            timeoutSeconds,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("sessionId").GetGuid();
    }

    private async Task<(string Status, string? Result)> GetStateAsync(Guid sessionId)
    {
        var response = await _client.GetAsync($"/api/sessions/{sessionId}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var result = doc.RootElement.GetProperty("result");
        return (doc.RootElement.GetProperty("status").GetString()!, result.ValueKind == JsonValueKind.Null ? null : result.GetString());
    }

    private async Task DecideAsync(Guid sessionId, long requestId, bool approved, string? reason = null)
    {
        var response = await _client.PostAsJsonAsync($"/api/sessions/{sessionId}/decision", new
        {
            requestId,
            approved,
            reason,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task ApproveFlow_InProgressThenCompleted()
    {
        var sessionId = await StartSessionAsync(101);
        (await GetStateAsync(sessionId)).Status.ShouldBe("InProgress");

        await DecideAsync(sessionId, 101, approved: true);

        var (status, result) = await GetStateAsync(sessionId);
        status.ShouldBe("Completed");
        result.ShouldBe("approved:101");
        Notifications.RequestIds.ShouldContain(101);
    }

    [Fact]
    public async Task RejectFlow_IncludesReason()
    {
        var sessionId = await StartSessionAsync(102);
        await DecideAsync(sessionId, 102, approved: false, reason: "too expensive");

        var (status, result) = await GetStateAsync(sessionId);
        status.ShouldBe("Completed");
        result.ShouldBe("rejected:102:too expensive");
    }

    [Fact]
    public async Task TimeoutFlow_WhenNobodyDecides()
    {
        var sessionId = await StartSessionAsync(103);
        await Scheduler.AdvanceAsync(TimeSpan.FromSeconds(61));

        var (status, result) = await GetStateAsync(sessionId);
        status.ShouldBe("Completed");
        result.ShouldBe("timeout:103");
    }

    [Fact]
    public async Task UnknownSession_Returns404()
    {
        var response = await _client.GetAsync($"/api/sessions/{Guid.NewGuid()}");
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>Shared factory tweaks: manual scheduler + recording notifications.</summary>
    protected static void ConfigureTestServices(
        IServiceCollection services,
        ManualScheduleService scheduler,
        RecordingNotifications notifications)
    {
        services.RemoveAll<IScheduleService>();
        services.AddSingleton<IScheduleService>(scheduler);

        services.RemoveAll<INotificationService>();
        services.AddSingleton<INotificationService>(notifications);

        // The dispatcher captured the original scheduler — rebuild it over the manual one.
        services.RemoveAll<ApprovalBootstrapper.ApprovalDispatcher>();
        services.AddSingleton<ApprovalBootstrapper.ApprovalDispatcher>();
    }

    [Trait("Category", "Fast")]
    public sealed class Fast : ApprovalApiTests
    {
        protected override WebApplicationFactory<Program> CreateFactory(
            ManualScheduleService scheduler, RecordingNotifications notifications)
        {
            var options = new DbContextOptionsBuilder<ApprovalDbContext>()
                .UseInMemoryDatabase($"approval-fast-{Guid.NewGuid():N}")
                .Options;

            return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<DbContextOptions<ApprovalDbContext>>();
                    services.AddSingleton(options);
                    ConfigureTestServices(services, scheduler, notifications);
                });
            });
        }
    }

    [Trait("Category", "Slow")]
    public sealed class Slow : ApprovalApiTests
    {
        private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17")
            .WithDatabase("approval_slow")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        private string _connectionString = null!;

        protected override WebApplicationFactory<Program> CreateFactory(
            ManualScheduleService scheduler, RecordingNotifications notifications)
        {
            return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ConnectionStrings:Approvals", _connectionString);
                builder.ConfigureServices(services => ConfigureTestServices(services, scheduler, notifications));
            });
        }

        public override async Task InitializeAsync()
        {
            await _container.StartAsync();
            _connectionString = _container.GetConnectionString();
            await base.InitializeAsync();
        }

        public override async Task DisposeAsync()
        {
            await base.DisposeAsync();
            await _container.DisposeAsync();
        }

        [Fact]
        public async Task RestartSurvival_ResultSurvivesProcessRestart()
        {
            var createResponse = await _client.PostAsJsonAsync("/api/sessions", new
            {
                requestId = 201L,
                title = "Restart test",
                amount = 10m,
                timeoutSeconds = 60,
            });
            createResponse.StatusCode.ShouldBe(HttpStatusCode.Created);
            using var doc = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
            var sessionId = doc.RootElement.GetProperty("sessionId").GetGuid();

            var decideResponse = await _client.PostAsJsonAsync($"/api/sessions/{sessionId}/decision", new
            {
                requestId = 201L,
                approved = true,
                reason = (string?)null,
            });
            decideResponse.StatusCode.ShouldBe(HttpStatusCode.Accepted);

            // "Restart": a brand-new factory/host over the same database.
            await using var restartedFactory = CreateFactory(new ManualScheduleService(), new RecordingNotifications());
            using var restartedClient = restartedFactory.CreateClient();

            var response = await restartedClient.GetAsync($"/api/sessions/{sessionId}");
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            using var restartedDoc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            restartedDoc.RootElement.GetProperty("status").GetString().ShouldBe("Completed");
            restartedDoc.RootElement.GetProperty("result").GetString().ShouldBe("approved:201");
        }
    }

    /// <summary>Test double for <see cref="INotificationService"/>.</summary>
    public sealed class RecordingNotifications : INotificationService
    {
        public List<long> RequestIds { get; } = [];

        public Task NotifyDecisionNeededAsync(ApprovalParameters parameters)
        {
            lock (RequestIds)
            {
                RequestIds.Add(parameters.RequestId);
            }
            return Task.CompletedTask;
        }
    }
}
