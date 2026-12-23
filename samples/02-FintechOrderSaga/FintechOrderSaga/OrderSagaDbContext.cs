using Microsoft.EntityFrameworkCore;
using Rx.Net.StateMachine.EntityFramework.ContextDfinition;
using Rx.Net.StateMachine.EntityFramework.Extensions;
using Rx.Net.StateMachine.EntityFramework.Tables;

namespace FintechOrderSaga;

/// <summary>
/// PostgreSQL DbContext hosting the state-machine tables next to app data.
/// The concurrency setup mirrors production Wisk/AddProcess exactly:
/// on PostgreSQL the <c>xmin</c> row-version is the optimistic-concurrency token
/// (the MsSql <c>[Timestamp]</c> byte[] token is ignored); on non-relational
/// providers (EF InMemory, Fast tests only) the byte[] token is kept and
/// <see cref="InMemoryConcurrencyExtensions.HandleConcurrency"/> simulates row versions.
/// A lost update surfaces as <c>DbUpdateConcurrencyException</c> →
/// <c>ConcurrencyException</c>, which <c>WorkflowManager</c> retries.
/// </summary>
public sealed class OrderSagaDbContext : DbContext
{
    private readonly IDisposable? _concurrencyHandler;

    public DbSet<ShopperContext> Shoppers => Set<ShopperContext>();

    public OrderSagaDbContext(DbContextOptions<OrderSagaDbContext> options) : base(options)
    {
        _concurrencyHandler = this.HandleConcurrency();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ConfigureSessions<ShopperContext, int>(opts =>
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

        modelBuilder.Entity<ShopperContext>(builder =>
        {
            builder.HasIndex(s => s.ShopperId).IsUnique();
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
