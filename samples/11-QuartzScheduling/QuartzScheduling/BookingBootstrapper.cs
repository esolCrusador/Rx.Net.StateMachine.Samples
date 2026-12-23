using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Quartz;
using Rx.Net.StateMachine.EntityFramework;
using Rx.Net.StateMachine.Persistance;
// Quartz.Serialization.Json also exports a JsonSerializerOptions — alias ours.
using StateMachineJsonOptions = System.Text.Json.JsonSerializerOptions;

namespace QuartzScheduling;

public static class BookingBootstrapper
{
    /// <summary>
    /// Registers the booking state machine. The Quartz scheduler is created
    /// and started by the caller (see <see cref="BookingQuartzSchedulerFactory"/>)
    /// because it must exist before this container — the job factory needs the
    /// built provider. Pattern:
    /// <code>
    /// var jobFactory = new MutableServiceProviderJobFactory();
    /// var scheduler = await BookingQuartzSchedulerFactory.CreateAsync(jobFactory, connStr);
    /// services.AddBookingSaga(_ =&gt; options, scheduler, new ConsoleNotificationSink());
    /// jobFactory.Provider = services.BuildServiceProvider();
    /// await scheduler.StartAsync();
    /// </code>
    /// </summary>
    public static IServiceCollection AddBookingSaga(
        this IServiceCollection services,
        Func<IServiceProvider, DbContextOptions<BookingDbContext>> createOptions,
        IScheduler quartzScheduler,
        INotificationSink notifications)
    {
        services.TryAddSingleton(new StateMachineJsonOptions());
        services.AddSingleton(quartzScheduler);
        services.AddSingleton<IBookingSchedulerActions>(new QuartzBookingScheduler(quartzScheduler));
        services.AddSingleton<QuartzDeliveryHub>();
        services.AddSingleton(notifications);

        return services
            .AddEFStateMachine()
            .WithContext<BookingContext>()
            .WithKey(ctx => ctx.BookingId)
            .AddAwaiterHandler<BookingConfirmed>(b => b.WithAwaiter<BookingConfirmedAwaiter>())
            .AddAwaiterHandler<ReminderDue>(b => b.WithAwaiter<ReminderDueAwaiter>())
            .AddAwaiterHandler<BookingDeadlineReached>(b => b.WithAwaiter<BookingDeadlineAwaiter>())
            .WithDbContext(sp => new BookingDbContext(createOptions(sp)))
            .WithDefaultUnitOfWork()
            .AddStateMachine<BookingContext>()
            .AddWorkflows(typeof(BookingBootstrapper).Assembly);
    }
}
