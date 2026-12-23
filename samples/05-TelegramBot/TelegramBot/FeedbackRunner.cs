using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rx.Net.StateMachine.Persistance;

namespace TelegramBot;

/// <summary>How a host (Telegram adapter or simulate mode) drives the feedback workflow.</summary>
public static class FeedbackRunner
{
    public static TelegramUserContext ContextFor(long chatId) => new() { ChatId = chatId };

    /// <summary>Sessions FK to the context row — seed the user once (idempotent).</summary>
    public static async Task EnsureUserAsync(DbContextOptions<TelegramDialogDbContext> options, long chatId, CancellationToken cancellationToken = default)
    {
        await using var db = new TelegramDialogDbContext(options);
        if (await db.Set<TelegramUserContext>().FindAsync(new object[] { chatId }, cancellationToken) is null)
        {
            db.Add(ContextFor(chatId));
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public static async Task<Guid> StartAsync(IServiceProvider services, long chatId, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        services.GetRequiredService<TelegramDialogBootstrapper.TelegramDialogDispatcher>().Wire();

        var workflowManager = services.GetRequiredService<WorkflowManager<TelegramUserContext>>();
        var parameters = new FeedbackParameters
        {
            ChatId = chatId,
            Timeout = timeout ?? TimeSpan.FromSeconds(120),
        };

        var handling = await workflowManager
            .Start<FeedbackParameters>(ContextFor(chatId), parameters)
            .Workflow<FeedbackWorkflow>(cancellationToken);

        return handling.SessionId
            ?? throw new InvalidOperationException("Workflow start did not return a session id.");
    }

    public static Task SendMessageAsync(IServiceProvider services, long chatId, string text, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<TelegramUserContext>>();
        return workflowManager.HandleEvent(new BotMessageReceived { ChatId = chatId, Text = text }, null, cancellationToken);
    }

    public static Task PressButtonAsync(IServiceProvider services, long chatId, string command, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<TelegramUserContext>>();
        return workflowManager.HandleEvent(new ButtonPressed { ChatId = chatId, Command = command }, null, cancellationToken);
    }

    public static Task<string?> WaitForResultAsync(IServiceProvider services, Guid sessionId, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<TelegramUserContext>>();
        return workflowManager.GetResult(sessionId, cancellationToken);
    }
}
