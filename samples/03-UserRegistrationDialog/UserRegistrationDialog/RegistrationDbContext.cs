using Microsoft.EntityFrameworkCore;
using Rx.Net.StateMachine.EntityFramework.ContextDfinition;
using Rx.Net.StateMachine.EntityFramework.Extensions;
using Rx.Net.StateMachine.EntityFramework.Tables;

namespace UserRegistrationDialog;

/// <summary>
/// PostgreSQL context hosting the state-machine tables. Same wiring as sample 02:
/// PostgreSQL identifier quoting/booleans, <c>xmin</c> optimistic-concurrency token
/// on relational databases, byte[] token simulated for EF InMemory (Fast tests only).
/// </summary>
public sealed class RegistrationDbContext : DbContext
{
    private readonly IDisposable? _concurrencyHandler;

    public DbSet<ChatUserContext> ChatUsers => Set<ChatUserContext>();

    public RegistrationDbContext(DbContextOptions<RegistrationDbContext> options) : base(options)
    {
        _concurrencyHandler = this.HandleConcurrency();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ConfigureSessions<ChatUserContext, long>(opts =>
        {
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

        modelBuilder.Entity<ChatUserContext>(builder =>
        {
            builder.HasIndex(c => c.ChatId).IsUnique();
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
