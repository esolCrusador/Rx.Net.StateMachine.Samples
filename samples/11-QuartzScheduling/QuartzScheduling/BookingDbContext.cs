using Microsoft.EntityFrameworkCore;
using Rx.Net.StateMachine.EntityFramework.ContextDfinition;
using Rx.Net.StateMachine.EntityFramework.Extensions;
using Rx.Net.StateMachine.EntityFramework.Tables;

namespace QuartzScheduling;

/// <summary>
/// PostgreSQL DbContext hosting the state-machine tables next to app data.
/// Concurrency mirrors the other samples / Wisk/AddProcess: on PostgreSQL
/// the <c>xmin</c> row-version is the optimistic token; on non-relational
/// providers (EF InMemory Fast tests) the byte[] token is kept and
/// <see cref="InMemoryConcurrencyExtensions.HandleConcurrency"/> simulates row versions.
/// The Quartz QRTZ_* tables live in the same database but are created by
/// <c>quartz_tables_postgres.sql</c>, not by EF (see <see cref="QuartzSchema"/>).
/// </summary>
public sealed class BookingDbContext : DbContext
{
    private readonly IDisposable? _concurrencyHandler;

    public DbSet<BookingContext> Bookings => Set<BookingContext>();

    public BookingDbContext(DbContextOptions<BookingDbContext> options) : base(options)
    {
        _concurrencyHandler = this.HandleConcurrency();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ConfigureSessions<BookingContext, long>(opts =>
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

        modelBuilder.Entity<BookingContext>(builder =>
        {
            builder.HasIndex(b => b.BookingId).IsUnique();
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
