using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rx.Net.StateMachine.Persistance;

namespace QuartzScheduling;

/// <summary>Host operations: start a booking, deliver the user's confirmation, read results.</summary>
public static class BookingRunner
{
    /// <summary>
    /// Points the Quartz delivery hub at this provider's WorkflowManager.
    /// Idempotent; call after every host (re)start before (re)starting the
    /// Quartz scheduler, so persisted triggers deliver into the new host.
    /// </summary>
    public static void WireDeliveryHub(IServiceProvider services)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<BookingContext>>();
        services.GetRequiredService<QuartzDeliveryHub>().Handler =
            @event => DispatchAsync(workflowManager, @event);
    }
    /// <summary>Sessions FK to the context row — seed the booking once (idempotent).</summary>
    public static async Task EnsureBookingAsync(
        DbContextOptions<BookingDbContext> options,
        long bookingId,
        string title,
        CancellationToken cancellationToken = default)
    {
        await using var db = new BookingDbContext(options);
        if (await db.Set<BookingContext>().FindAsync(new object[] { bookingId }, cancellationToken) is null)
        {
            db.Add(new BookingContext { BookingId = bookingId, Title = title });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Wires the Quartz delivery hub to <c>WorkflowManager.HandleEvent</c> and
    /// starts the workflow. The hub wiring is idempotent — calling Start twice
    /// (e.g. after a host restart in tests) just re-points it at the new manager.
    /// </summary>
    public static async Task<Guid> StartAsync(
        IServiceProvider services,
        BookingParameters parameters,
        CancellationToken cancellationToken = default)
    {
        WireDeliveryHub(services);
        var workflowManager = services.GetRequiredService<WorkflowManager<BookingContext>>();

        var context = new BookingContext { BookingId = parameters.BookingId, Title = parameters.Title };
        var handling = await workflowManager
            .Start<BookingParameters>(context, parameters)
            .Workflow<BookingReminderWorkflow>(cancellationToken);

        return handling.SessionId
            ?? throw new InvalidOperationException("Workflow start did not return a session id.");
    }

    /// <summary>The user confirms the booking (app-level event, not Quartz-produced).</summary>
    public static Task DeliverConfirmedAsync(
        IServiceProvider services,
        long bookingId,
        CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<BookingContext>>();
        return workflowManager.HandleEvent(
            new BookingConfirmed { BookingId = bookingId }, null, cancellationToken);
    }

    public static Task<string?> WaitForResultAsync(
        IServiceProvider services,
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        var workflowManager = services.GetRequiredService<WorkflowManager<BookingContext>>();
        return workflowManager.GetResult(sessionId, cancellationToken);
    }

    private static async Task DispatchAsync(WorkflowManager<BookingContext> workflowManager, object @event)
    {
        switch (@event)
        {
            case ReminderDue reminder:
                await workflowManager.HandleEvent(reminder, null, CancellationToken.None);
                break;
            case BookingDeadlineReached deadline:
                await workflowManager.HandleEvent(deadline, null, CancellationToken.None);
                break;
            default:
                throw new NotSupportedException($"Unknown booking event {@event.GetType().Name}");
        }
    }
}
