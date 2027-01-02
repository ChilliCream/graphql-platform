using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Scheduling;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Provides extension methods on <see cref="IEntityFrameworkCoreBuilder"/> for registering
/// core scheduling interceptors that signal the scheduler after save and transaction commit and
/// follow the outcome of a transaction.
/// </summary>
public static class SchedulingEntityFrameworkCorePersistenceBuilderExtensions
{
    /// <summary>
    /// Registers the core scheduling infrastructure, including EF Core interceptors that signal the
    /// scheduler when changes are saved or transactions are committed, and that report to delivery
    /// observers how a transaction ended.
    /// </summary>
    /// <param name="builder">The Entity Framework Core builder to configure.</param>
    /// <returns>The same <paramref name="builder"/> instance for chaining.</returns>
    public static IEntityFrameworkCoreBuilder UseSchedulingCore(this IEntityFrameworkCoreBuilder builder)
    {
        builder.HostBuilder.UseSchedulerCore();

        builder.ConfigureEntityFrameworkServices(static services =>
        {
            // Before the signal, so that an outcome is reported before the scheduler wakes.
            services.AddTransactionTracking();
            services.AddSingleton<IInterceptor, SchedulingDbTransactionInterceptor>();
            services.AddSingleton<IInterceptor, SchedulingSaveChangesInterceptor>();
        });
        return builder;
    }
}
