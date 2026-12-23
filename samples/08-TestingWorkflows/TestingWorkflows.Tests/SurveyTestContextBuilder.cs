using Microsoft.EntityFrameworkCore;

namespace TestingWorkflows.Tests;

/// <summary>
/// The single place that knows how to build DbContext options per tier —
/// adapted from the lib's own <c>StateMachineTestContextBuilder</c>
/// (<c>Fast()</c>/<c>Slow()</c>), with PostgreSQL/Testcontainers instead of
/// the lib tests' local SQL Server. Every sample's tests copy this shape:
/// the ONLY difference between tiers is what this builder returns.
/// </summary>
public static class SurveyTestContextBuilder
{
    /// <summary>EF InMemory with a unique database per test — logic speed, zero infrastructure.</summary>
    public static DbContextOptions<SurveyDbContext> Fast()
    {
        return new DbContextOptionsBuilder<SurveyDbContext>()
            .UseInMemoryDatabase($"survey-fast-{Guid.NewGuid():N}")
            .Options;
    }

    /// <summary>Real PostgreSQL from a Testcontainers container connection string.</summary>
    public static DbContextOptions<SurveyDbContext> Slow(string connectionString)
    {
        return new DbContextOptionsBuilder<SurveyDbContext>()
            .UseNpgsql(connectionString)
            .Options;
    }
}
