using Microsoft.EntityFrameworkCore;
using Rx.Net.StateMachine.EntityFramework.ContextDfinition;
using Rx.Net.StateMachine.EntityFramework.Extensions;
using Rx.Net.StateMachine.EntityFramework.Tables;

namespace TestingWorkflows;

/// <summary>
/// PostgreSQL DbContext (production-shaped, same as every other sample):
/// <c>xmin</c> is the optimistic-concurrency token on PostgreSQL; on EF
/// InMemory (Fast tests) the byte[] token is kept and
/// <see cref="InMemoryConcurrencyExtensions.HandleConcurrency"/> simulates row versions.
/// The SAME DbContext code runs in both test tiers — that is the point of sample 08.
/// </summary>
public sealed class SurveyDbContext : DbContext
{
    private readonly IDisposable? _concurrencyHandler;

    public DbSet<SurveyContext> Participants => Set<SurveyContext>();

    public SurveyDbContext(DbContextOptions<SurveyDbContext> options) : base(options)
    {
        _concurrencyHandler = this.HandleConcurrency();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ConfigureSessions<SurveyContext, long>(opts =>
        {
            // PostgreSQL identifier quoting / boolean literals (defaults are SQL Server style).
            opts.EscapePropertyName = name => $"\"{name}\"";
            opts.GetBoolean = _ => "true";
            opts.ConfigureSessionStateTable = st =>
            {
                if (Database.IsNpgsql())
                {
                    st.Ignore(m => m.ConcurrencyToken)
                        .Property(m => m.PostgressConcurrencyToken)
                        .ValueGeneratedOnAddOrUpdate();
                }
                else
                {
                    st.Ignore(m => m.PostgressConcurrencyToken);
                }
            };
        });

        modelBuilder.Entity<SurveyContext>(builder =>
        {
            builder.HasIndex(p => p.ParticipantId).IsUnique();
        });
    }

    public override void Dispose()
    {
        _concurrencyHandler?.Dispose();
        base.Dispose();
    }

    public override ValueTask DisposeAsync()
    {
        _concurrencyHandler?.Dispose();
        return base.DisposeAsync();
    }
}
