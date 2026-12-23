using TestingWorkflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Scripted demo on real PostgreSQL (same workflow the tests drive):
//   (default)   participant answers the question
//   --timeout   participant never answers -> survey timeout fires
// Connection string: env ConnectionStrings__Survey, else the docker-compose default.

var mode = args.FirstOrDefault() ?? "--answer";
var connectionString =
    Environment.GetEnvironmentVariable("ConnectionStrings__Survey")
    ?? "Host=127.0.0.1;Port=15432;Database=rxsm_survey;Username=postgres;Password=postgres";

const long participantId = 7;

var services = new ServiceCollection();
services.AddLogging(logging => logging.AddConsole().SetMinimumLevel(LogLevel.Warning));
services.AddSurvey(connectionString);
await using var provider = services.BuildServiceProvider();

var options = new DbContextOptionsBuilder<SurveyDbContext>().UseNpgsql(connectionString).Options;
using (var db = new SurveyDbContext(options))
{
    await db.Database.EnsureCreatedAsync();
}
await SurveyRunner.EnsureParticipantAsync(options, participantId);

var parameters = new SurveyParameters
{
    ParticipantId = participantId,
    Question = "What is your favorite color?",
    Timeout = mode == "--timeout" ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(60),
};
var sessionId = await SurveyRunner.StartAsync(provider, parameters);
Console.WriteLine($"Survey session {sessionId} started (mode {mode}).");

if (mode != "--timeout")
{
    await Task.Delay(300);
    await SurveyRunner.SendMessageAsync(provider, participantId, "Blue");
}

using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var result = await SurveyRunner.WaitForResultAsync(provider, sessionId, cts.Token);
Console.WriteLine($"Result: {result}");
