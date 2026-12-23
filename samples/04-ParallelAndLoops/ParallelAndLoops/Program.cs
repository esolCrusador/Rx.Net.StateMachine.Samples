using ParallelAndLoops;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Demo modes:
//   (default)   sources arrive out of order, approval granted, publisher fails twice then succeeds
//   --reject    approval denied -> nothing is published
//   --exhaust   publisher never succeeds -> publish loop exhausts its attempts
// Connection string: env ConnectionStrings__Reports, else the docker-compose default.

var mode = args.FirstOrDefault() ?? "--success";
var connectionString =
    Environment.GetEnvironmentVariable("ConnectionStrings__Reports")
    ?? "Host=127.0.0.1;Port=15432;Database=rxsm_reports;Username=postgres;Password=postgres";

// Unique per run by default: approval/delay awaiter ids embed the report id, so
// leftover sessions from previous runs stay isolated. Override with --report=N.
var reportArg = args.FirstOrDefault(a => a.StartsWith("--report=", StringComparison.Ordinal));
var reportId = reportArg is not null
    ? int.Parse(reportArg["--report=".Length..])
    : Random.Shared.Next(1, 1_000_000_000);

var publisher = new FakePublisher
{
    FailFirstAttempts = mode == "--exhaust" ? int.MaxValue : 2,
};

var services = new ServiceCollection();
services.AddLogging(logging => logging.AddConsole().SetMinimumLevel(LogLevel.Warning));
services.AddReportPipeline(connectionString, publisher: publisher);
await using var provider = services.BuildServiceProvider();

var options = new DbContextOptionsBuilder<ReportDbContext>().UseNpgsql(connectionString).Options;
using (var db = new ReportDbContext(options))
{
    await db.Database.EnsureCreatedAsync();
}
await ReportRunner.EnsureReportAsync(options, reportId);

var parameters = new ReportParameters { ReportId = reportId, RetryDelay = TimeSpan.FromSeconds(1) };
var sessionId = await ReportRunner.StartAsync(provider, parameters);
Console.WriteLine($"Report {reportId} pipeline started, session {sessionId}.");

// Sources become ready out of order — WhenAll waits for every branch.
foreach (var source in new[] { "warehouse", "crm", "billing" })
{
    await ReportRunner.SourceReadyAsync(provider, source);
    Console.WriteLine($"source {source} ready");
    await Task.Delay(200);
}

await ReportRunner.DecideAsync(provider, reportId, approved: mode != "--reject");
Console.WriteLine(mode == "--reject" ? "approval rejected" : "approval granted");

using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
var result = await ReportRunner.WaitForResultAsync(provider, sessionId, cts.Token);
Console.WriteLine($"Result: {result}");
Console.WriteLine($"Publish attempts: {publisher.Attempts}");
