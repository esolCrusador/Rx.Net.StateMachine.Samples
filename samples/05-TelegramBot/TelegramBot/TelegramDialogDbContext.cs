using Microsoft.EntityFrameworkCore;
using Rx.Net.StateMachine.EntityFramework.ContextDfinition;
using Rx.Net.StateMachine.EntityFramework.Extensions;
using Rx.Net.StateMachine.EntityFramework.Tables;

namespace TelegramBot;

/// <summary>
/// PostgreSQL DbContext hosting the state-machine tables next to app data.
/// Concurrency mirrors Wisk/AddProcess: on PostgreSQL the <c>xmin</c>
/// row-version is the optimistic token (MsSql byte[] token ignored); on
/// non-relational providers (EF InMemory Fast tests) the byte[] token is kept
/// and <see cref="InMemoryConcurrencyExtensions.HandleConcurrency"/> simulates row versions.
/// </summary>
public sealed class TelegramDialogDbContext : DbContext
{
    private readonly IDisposable? _concurrencyHandler;

    public DbSet<TelegramUserContext> Users => Set<TelegramUserContext>();

    public TelegramDialogDbContext(DbContextOptions<TelegramDialogDbContext> options) : base(options)
    {
        _concurrencyHandler = this.HandleConcurrency();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ConfigureSessions<TelegramUserContext, long>(opts =>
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

        modelBuilder.Entity<TelegramUserContext>(builder =>
        {
            builder.HasIndex(u => u.ChatId).IsUnique();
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
