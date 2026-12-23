using PersistedApi;
using Microsoft.EntityFrameworkCore;
using Rx.Net.StateMachine.States;

// PersistedApi — an approval workflow behind a minimal HTTP API.
// Sessions live in PostgreSQL: restart the process at any point and every
// in-flight approval resumes from the database.
//
//   POST /api/sessions                        start an approval (body: requestId, title, amount, timeoutSeconds?)
//   POST /api/sessions/{sessionId}/decision   deliver a decision (body: requestId, approved, reason?)
//   GET  /api/sessions/{sessionId}            status (+ result once completed)
//   GET  /health
//
// Connection string: configuration "ConnectionStrings:Approvals"
// (env ConnectionStrings__Approvals), else the docker-compose default.

var builder = WebApplication.CreateBuilder(args);

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.UseUrls("http://127.0.0.1:5180");
}

var connectionString =
    builder.Configuration.GetConnectionString("Approvals")
    ?? "Host=127.0.0.1;Port=15432;Database=rxsm_approvals;Username=postgres;Password=postgres";

var options = new DbContextOptionsBuilder<ApprovalDbContext>().UseNpgsql(connectionString).Options;

// Options are resolved from DI (not captured) so tests can swap the provider
// (EF InMemory for Fast tier, Testcontainers PostgreSQL for Slow tier).
builder.Services.AddSingleton(options);
builder.Services.AddApprovalWorkflow(
    sp => sp.GetRequiredService<DbContextOptions<ApprovalDbContext>>());

var app = builder.Build();

// Create the schema if needed (demo convenience; production would use migrations).
{
    var startupOptions = app.Services.GetRequiredService<DbContextOptions<ApprovalDbContext>>();
    await using var db = new ApprovalDbContext(startupOptions);
    await db.Database.EnsureCreatedAsync();
}

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/api/sessions", async (StartApprovalRequest request, IServiceProvider services, CancellationToken cancellationToken) =>
{
    var dbOptions = services.GetRequiredService<DbContextOptions<ApprovalDbContext>>();
    var parameters = new ApprovalParameters
    {
        RequestId = request.RequestId,
        Title = request.Title,
        Amount = request.Amount,
        Timeout = TimeSpan.FromSeconds(request.TimeoutSeconds ?? 60),
    };

    await ApprovalRunner.EnsureRequestAsync(dbOptions, parameters, cancellationToken);
    var sessionId = await ApprovalRunner.StartAsync(services, parameters, cancellationToken);

    return Results.Created($"/api/sessions/{sessionId}", new { sessionId, request.RequestId });
});

app.MapPost("/api/sessions/{sessionId:guid}/decision", async (
    Guid sessionId,
    DecisionRequest request,
    IServiceProvider services,
    CancellationToken cancellationToken) =>
{
    // The event is routed to the session parked on approval-{requestId};
    // sessionId is accepted for REST symmetry/logging and echoed back.
    await ApprovalRunner.DecideAsync(services, new ApprovalDecided
    {
        RequestId = request.RequestId,
        Approved = request.Approved,
        Reason = request.Reason,
    }, cancellationToken);

    return Results.Accepted($"/api/sessions/{sessionId}", new { sessionId, request.RequestId });
});

app.MapGet("/api/sessions/{sessionId:guid}", async (Guid sessionId, IServiceProvider services, CancellationToken cancellationToken) =>
{
    var status = await ApprovalRunner.GetStatusAsync(services, sessionId, cancellationToken);
    if (status is null)
    {
        return Results.NotFound(new { sessionId });
    }

    string? result = null;
    if (status == SessionStateStatus.Completed)
    {
        result = await ApprovalRunner.WaitForResultAsync(services, sessionId, cancellationToken);
    }

    return Results.Ok(new { sessionId, status = status.Value.ToString(), result });
});

app.Run();

public sealed record StartApprovalRequest(long RequestId, string Title, decimal Amount, int? TimeoutSeconds);

public sealed record DecisionRequest(long RequestId, bool Approved, string? Reason);
