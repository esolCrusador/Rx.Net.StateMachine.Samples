using Rx.Net.StateMachine;
using Rx.Net.StateMachine.Flow;
using Rx.Net.StateMachine.WorkflowFactories;

namespace QuartzScheduling;

/// <summary>
/// Booking lifecycle driven by Quartz:
/// <list type="number">
/// <item>notify "booking confirmed" once (replay-guarded);</item>
/// <item>schedule a one-shot deadline job and a cron reminder job (replay-guarded);</item>
/// <item>race three endings: user confirms, reminders run out, deadline hits;</item>
/// <item>on any ending, delete the booking's Quartz jobs/triggers (cleanup).</item>
/// </list>
/// The reminder loop is a <c>Loop</c> over <c>StopAndWait&lt;ReminderDue&gt;</c>;
/// the Quartz cron job reschedules itself with the next sequence number, so
/// the workflow never touches Quartz after step 2 — except cleanup.
/// </summary>
public sealed class BookingReminderWorkflow(
    IBookingSchedulerActions scheduler,
    INotificationSink notifications) : Workflow<BookingParameters>
{
    public const string Id = "BookingReminderWorkflow-v1";

    public override string WorkflowId => Id;

    public override IFlow<string?> Execute(IFlow<BookingParameters> flow)
    {
        return flow
            .Persist("Initialized")
            .SelectAsync(async (parameters, scope) =>
            {
                if (!scope.TryGetStep<BookingParameters>("ConfirmedNotified", out _))
                {
                    await notifications.NotifyAsync(
                        $"Booking {parameters.BookingId} confirmed: {parameters.Title}");
                }
                return parameters;
            })
            .Persist("ConfirmedNotified")
            .SelectAsync(async (parameters, scope) =>
            {
                // Guarded by the Persist below: on replay the checkpoint exists
                // and we must not schedule a second pair of triggers.
                if (!scope.TryGetStep<BookingParameters>("TriggersScheduled", out _))
                {
                    await scheduler.ScheduleDeadlineAsync(parameters.BookingId, parameters.DeadlineDelay);
                    await scheduler.ScheduleReminderAsync(
                        parameters.BookingId, parameters.ReminderCronExpression);
                }
                return parameters;
            })
            .Persist("TriggersScheduled")
            // All three threads carry (bookingId, outcome) so cleanup after the
            // race knows which triggers to delete. The booking id travels as
            // data — the loser threads' steps are invisible here anyway.
            .WhenAny("wait",
                flow => flow
                    .Select((parameters, scope) => scope.StopAndWait<BookingConfirmed>(
                            "BookingConfirmed",
                            new BookingConfirmedAwaiter(parameters.BookingId))
                        .Select(_ => (BookingId: parameters.BookingId, Outcome: (string?)$"confirmed:{parameters.BookingId}"))),
                flow => flow
                    .Select((parameters, scope) => ReminderLoop(parameters, scope)),
                flow => flow
                    .Select((parameters, scope) => scope.StopAndWait<BookingDeadlineReached>(
                            "BookingDeadline",
                            new BookingDeadlineAwaiter(parameters.BookingId))
                        .Select(_ => (BookingId: parameters.BookingId, Outcome: (string?)$"expired:{parameters.BookingId}:deadline"))))
            .SelectAsync(async (finished, _) =>
            {
                // Cleanup on every ending: no orphan triggers left in Quartz.
                await scheduler.DeleteAllAsync(finished.BookingId);
                return finished.Outcome;
            });
    }

    /// <summary>
    /// Waits for reminder events one by one. The loop's persisted recursion
    /// depth IS the reminder counter (depth 1 = first reminder), which is
    /// replay-safe by construction — no sequence numbers in the Quartz job
    /// data needed. Each iteration notifies once (checkpoint-guarded) and
    /// exits when the count reaches <see cref="BookingParameters.MaxReminders"/>.
    /// </summary>
    private IFlow<(long BookingId, string? Outcome)> ReminderLoop(
        BookingParameters parameters,
        StateMachineScope scope)
    {
        return scope.Loop("reminders",
                iterationScope => iterationScope.StartFlow(parameters)
                    .Select((par, sc) => sc.StopAndWait<ReminderDue>(
                        "ReminderWait",
                        new ReminderDueAwaiter(par.BookingId)))
                    .SelectAsync(async (due, sc) =>
                    {
                        // "ReminderNotified" is persisted right after this step:
                        // on replay at this loop depth it exists and we skip.
                        if (!sc.TryGetStep<ReminderDue>("ReminderNotified", out _))
                        {
                            var reminderNumber = sc.GetRecoursionDepth() ?? 1;
                            await notifications.NotifyAsync(
                                $"Reminder #{reminderNumber} for booking {due.BookingId}: {parameters.Title}");
                        }
                        return sc.GetRecoursionDepth() ?? 1;
                    })
                    .Persist("ReminderNotified"),
                count => count >= parameters.MaxReminders)
            .Select(count => (BookingId: parameters.BookingId,
                Outcome: (string?)$"expired:{parameters.BookingId}:reminders-{count}"));
    }
}
