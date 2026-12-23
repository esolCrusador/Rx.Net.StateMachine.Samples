using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rx.Net.StateMachine.Persistance;

namespace UserRegistrationDialog;

/// <summary>How a chat host drives the registration workflow: start, then feed messages/buttons as events.</summary>
public static class RegistrationRunner
{
    public static ChatUserContext ContextFor(long chatId) => new() { ChatId = chatId };

    /// <summary>Sessions FK to the context row — seed the chat user once (idempotent).</summary>
    public static async Task EnsureChatUserAsync(DbContextOptions<RegistrationDbContext> options, long chatId, CancellationToken cancellationToken = default)
    {
        await using var db = new RegistrationDbContext(options);
        if (await db.Set<ChatUserContext>().FindAsync(new object[] { chatId }, cancellationToken) is null)
        {
            db.Add(new ChatUserContext { ChatId = chatId });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public static async Task<Guid> StartAsync(IServiceProvider services, long chatId, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        services.GetRequiredService<RegistrationBootstrapper.RegistrationDispatcher>().Wire();

        var workflowManager = services.GetRequiredService<WorkflowManager<ChatUserContext>>();
        var parameters = new RegistrationParameters
        {
            ChatId = chatId,
            Timeout = timeout ?? TimeSpan.FromSeconds(60),
        };

        var handling = await workflowManager
            .Start<RegistrationParameters>(ContextFor(chatId), parameters)
            .Workflow<RegistrationWorkflow>(cancellationToken);

        return handling.SessionId
            ?? throw new InvalidOperationException("Workflow start did not return a session id.");
    }

    public static Task SendMessageAsync(IServiceProvider services, long chatId, string text, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<ChatUserContext>>();
        return workflowManager.HandleEvent(new BotMessageReceived { ChatId = chatId, Text = text }, null, cancellationToken);
    }

    public static Task PressButtonAsync(IServiceProvider services, long chatId, string command, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<ChatUserContext>>();
        return workflowManager.HandleEvent(new ButtonPressed { ChatId = chatId, Command = command }, null, cancellationToken);
    }

    public static Task<string?> WaitForResultAsync(IServiceProvider services, Guid sessionId, CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<ChatUserContext>>();
        return workflowManager.GetResult(sessionId, cancellationToken);
    }
}
