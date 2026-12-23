using Rx.Net.StateMachine.Events;

namespace QuartzScheduling;

/// <summary>
/// Workflow input: how long until the booking hard deadline, how often to
/// nudge the user meanwhile (Quartz cron), and how many nudges are enough.
/// </summary>
public sealed class BookingParameters
{
    public required long BookingId { get; init; }
    public required string Title { get; init; }
    public required TimeSpan DeadlineDelay { get; init; }
    public required string ReminderCronExpression { get; init; }
    public required int MaxReminders { get; init; }
}

/// <summary>User confirmed the booking (delivered by the app, not by Quartz).</summary>
public sealed class BookingConfirmed
{
    public required long BookingId { get; init; }
}

/// <summary>
/// Produced by the cron reminder Quartz job on every tick. Carries no
/// sequence number: the workflow counts deliveries itself (its <c>Loop</c>
/// recursion depth), so the job stays stateless and the cron trigger simply
/// recurs until cleanup deletes it.
/// </summary>
public sealed class ReminderDue
{
    public required long BookingId { get; init; }
}

/// <summary>Produced by the one-shot deadline Quartz job.</summary>
public sealed class BookingDeadlineReached
{
    public required long BookingId { get; init; }
}

public sealed class BookingConfirmedAwaiter : IEventAwaiter<BookingConfirmed>
{
    public BookingConfirmedAwaiter(long bookingId) => AwaiterId = $"booking-confirmed-{bookingId}";

    public BookingConfirmedAwaiter(BookingConfirmed @event) => AwaiterId = $"booking-confirmed-{@event.BookingId}";

    public string AwaiterId { get; }
}

public sealed class ReminderDueAwaiter : IEventAwaiter<ReminderDue>
{
    public ReminderDueAwaiter(long bookingId) => AwaiterId = $"booking-reminder-{bookingId}";

    public ReminderDueAwaiter(ReminderDue @event) => AwaiterId = $"booking-reminder-{@event.BookingId}";

    public string AwaiterId { get; }
}

public sealed class BookingDeadlineAwaiter : IEventAwaiter<BookingDeadlineReached>
{
    public BookingDeadlineAwaiter(long bookingId) => AwaiterId = $"booking-deadline-{bookingId}";

    public BookingDeadlineAwaiter(BookingDeadlineReached @event) => AwaiterId = $"booking-deadline-{@event.BookingId}";

    public string AwaiterId { get; }
}
