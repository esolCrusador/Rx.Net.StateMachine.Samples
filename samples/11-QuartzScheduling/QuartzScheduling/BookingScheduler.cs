using System.Collections.Specialized;
using Microsoft.Extensions.DependencyInjection;
using Quartz;
using Quartz.Impl;
using Quartz.Spi;

namespace QuartzScheduling;

/// <summary>Trigger/job naming shared by the scheduler actions, the jobs and cleanup.</summary>
public static class BookingTriggerKeys
{
    public const string Group = "bookings";

    public static JobKey DeadlineJob(long bookingId) => new($"deadline-{bookingId}", Group);

    public static TriggerKey DeadlineTrigger(long bookingId) => new($"deadline-{bookingId}", Group);

    public static JobKey ReminderJob(long bookingId) => new($"cron-reminder-{bookingId}", Group);

    public static TriggerKey ReminderTrigger(long bookingId) => new($"reminder-{bookingId}", Group);
}

/// <summary>
/// The workflow-facing scheduling surface. Implementations schedule Quartz
/// jobs/triggers; the jobs deliver events back through <see cref="QuartzDeliveryHub"/>.
/// Cleanup is part of the contract: whoever finishes a booking deletes its triggers.
/// </summary>
public interface IBookingSchedulerActions
{
    /// <summary>One-shot job firing after <paramref name="delay"/> ("confirm within X or it expires").</summary>
    Task ScheduleDeadlineAsync(long bookingId, TimeSpan delay, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cron job delivering <see cref="ReminderDue"/> on every tick of
    /// <paramref name="cronExpression"/>. The trigger recurs by itself — the
    /// job never reschedules anything; the workflow counts deliveries and
    /// cleanup deletes the job when the booking ends.
    /// </summary>
    Task ScheduleReminderAsync(long bookingId, string cronExpression, CancellationToken cancellationToken = default);

    /// <summary>Delete deadline + reminder jobs (and their triggers) for a booking.</summary>
    Task DeleteAllAsync(long bookingId, CancellationToken cancellationToken = default);
}

/// <summary>Quartz-backed <see cref="IBookingSchedulerActions"/>.</summary>
public sealed class QuartzBookingScheduler(IScheduler scheduler) : IBookingSchedulerActions
{
    public async Task ScheduleDeadlineAsync(long bookingId, TimeSpan delay, CancellationToken cancellationToken = default)
    {
        var job = JobBuilder.Create<DeadlineJob>()
            .WithIdentity(BookingTriggerKeys.DeadlineJob(bookingId))
            .UsingJobData("bookingId", bookingId)
            .Build();

        var trigger = TriggerBuilder.Create()
            .WithIdentity(BookingTriggerKeys.DeadlineTrigger(bookingId))
            .StartAt(DateTimeOffset.UtcNow.Add(delay))
            .Build();

        await scheduler.ScheduleJob(job, trigger, cancellationToken);
    }

    public async Task ScheduleReminderAsync(long bookingId, string cronExpression, CancellationToken cancellationToken = default)
    {
        var job = JobBuilder.Create<CronReminderJob>()
            .WithIdentity(BookingTriggerKeys.ReminderJob(bookingId))
            .UsingJobData("bookingId", bookingId)
            .Build();

        var trigger = TriggerBuilder.Create()
            .WithIdentity(BookingTriggerKeys.ReminderTrigger(bookingId))
            .WithCronSchedule(cronExpression)
            .Build();

        // Idempotent re-schedule: replace any existing job+trigger pair for this booking.
        await scheduler.DeleteJob(BookingTriggerKeys.ReminderJob(bookingId), cancellationToken);
        await scheduler.ScheduleJob(job, trigger, cancellationToken);
    }

    public async Task DeleteAllAsync(long bookingId, CancellationToken cancellationToken = default)
    {
        await scheduler.DeleteJob(BookingTriggerKeys.DeadlineJob(bookingId), cancellationToken);
        await scheduler.DeleteJob(BookingTriggerKeys.ReminderJob(bookingId), cancellationToken);
    }
}

/// <summary>
/// Delivery seam between Quartz jobs and the state machine: a singleton
/// holder for the handler that forwards events to <c>WorkflowManager.HandleEvent</c>.
/// Jobs stay free of scoped-service concerns; the runner wires the handler.
/// </summary>
public sealed class QuartzDeliveryHub
{
    public Func<object, Task>? Handler { get; set; }

    public Task DeliverAsync(object @event)
        => Handler?.Invoke(@event) ?? Task.CompletedTask;
}

/// <summary>Fires once per booking deadline and delivers <see cref="BookingDeadlineReached"/>.</summary>
public sealed class DeadlineJob(QuartzDeliveryHub hub) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var bookingId = context.JobDetail.JobDataMap.GetLong("bookingId");
        await hub.DeliverAsync(new BookingDeadlineReached { BookingId = bookingId });
    }
}

/// <summary>
/// Fires on every tick of the booking's cron trigger and delivers
/// <see cref="ReminderDue"/>. Deliberately stateless: no counting, no
/// self-rescheduling. (Recreating the cron trigger after each fire makes it
/// fire again immediately — verified experimentally; a cron trigger already
/// recurs on its own.) The workflow counts deliveries via its loop depth.
/// </summary>
public sealed class CronReminderJob(QuartzDeliveryHub hub) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var bookingId = context.JobDetail.JobDataMap.GetLong("bookingId");
        await hub.DeliverAsync(new ReminderDue { BookingId = bookingId });
    }
}

/// <summary>
/// Minimal DI job factory: creates a scope per execution and resolves the job
/// from it. The service provider is settable because the scheduler must exist
/// before the container is built (the bootstrapper registers the scheduler
/// instance). Production code would use Quartz.Extensions.DependencyInjection's
/// <c>MicrosoftDependencyInjectionJobFactory</c> with hosted-service wiring.
/// </summary>
public sealed class MutableServiceProviderJobFactory : IJobFactory
{
    public IServiceProvider? Provider { get; set; }

    public IJob NewJob(TriggerFiredBundle bundle, IScheduler scheduler)
    {
        var provider = Provider
            ?? throw new InvalidOperationException("Job factory used before the service provider was assigned.");

        var scope = provider.CreateScope();
        try
        {
            var job = (IJob)ActivatorUtilities.CreateInstance(scope.ServiceProvider, bundle.JobDetail.JobType);
            return new ScopedJob(job, scope);
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    public void ReturnJob(IJob job)
    {
        if (job is ScopedJob scoped)
        {
            scoped.Dispose();
        }
    }

    private sealed class ScopedJob(IJob inner, IServiceScope scope) : IJob, IDisposable
    {
        public Task Execute(IJobExecutionContext context) => inner.Execute(context);

        public void Dispose() => scope.Dispose();
    }
}

/// <summary>Creates Quartz schedulers: RAM for Fast tests, persistent AdoJobStore otherwise.</summary>
public static class BookingQuartzSchedulerFactory
{
    /// <summary>
    /// Creates (but does not start) a scheduler. Assign
    /// <see cref="MutableServiceProviderJobFactory.Provider"/> and call
    /// <c>scheduler.Start()</c> once the DI container exists.
    /// </summary>
    public static async Task<IScheduler> CreateAsync(
        MutableServiceProviderJobFactory jobFactory,
        string? persistentConnectionString,
        CancellationToken cancellationToken = default)
    {
        var properties = new NameValueCollection
        {
            ["quartz.scheduler.instanceName"] = "RxSmBooking",
        };

        if (persistentConnectionString is not null)
        {
            // AdoJobStore on the same PostgreSQL database as the session tables.
            // Triggers therefore survive process restarts — the whole point of
            // this sample compared to an in-memory Task.Delay scheduler.
            properties["quartz.jobStore.type"] = "Quartz.Impl.AdoJobStore.JobStoreTX, Quartz";
            properties["quartz.jobStore.dataSource"] = "default";
            properties["quartz.jobStore.tablePrefix"] = "QRTZ_";
            properties["quartz.jobStore.driverDelegateType"] = "Quartz.Impl.AdoJobStore.PostgreSQLDelegate, Quartz";
            properties["quartz.dataSource.default.provider"] = "Npgsql";
            properties["quartz.dataSource.default.connectionString"] = persistentConnectionString;
            // Required for any non-RAM store in Quartz 3.x: the bookingId
            // entry in JobDataMap rides in JSON (Quartz.Serialization.Json package).
            properties["quartz.serializer.type"] = "json";
        }

        var factory = new StdSchedulerFactory(properties);
        var scheduler = await factory.GetScheduler(cancellationToken);
        scheduler.JobFactory = jobFactory;
        return scheduler;
    }
}
