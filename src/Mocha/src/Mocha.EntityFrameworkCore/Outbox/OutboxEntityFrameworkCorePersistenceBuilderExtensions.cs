using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Mocha.Outbox;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Provides extension methods on <see cref="IEntityFrameworkCoreBuilder"/> for registering
/// core outbox interceptors that signal the outbox processor after save and transaction commit.
/// </summary>
public static class OutboxEntityFrameworkCorePersistenceBuilderExtensions
{
    /// <summary>
    /// Registers the core outbox infrastructure, including the outbox signal of the context and EF Core
    /// interceptors that signal the outbox processor when changes are saved or transactions are committed.
    /// </summary>
    /// <param name="builder">The Entity Framework Core builder to configure.</param>
    /// <returns>The same <paramref name="builder"/> instance for chaining.</returns>
    public static IEntityFrameworkCoreBuilder UseOutboxCore(this IEntityFrameworkCoreBuilder builder)
    {
        if (builder.Services.Any(descriptor =>
            descriptor.ServiceType == typeof(OutboxDbContextRegistration)
            && descriptor.ImplementationInstance is OutboxDbContextRegistration registration
            && registration.ContextType == builder.ContextType))
        {
            return builder;
        }

        builder.Services.AddSingleton(new OutboxDbContextRegistration(builder.ContextType));
        builder.Services.TryAddKeyedSingleton<IOutboxSignal, MessageBusOutboxSignal>(builder.ContextType);
        builder.HostBuilder.UseOutboxCore();

        builder.ConfigureEntityFrameworkServices(static (_, services) =>
        {
            services.AddSingleton<IInterceptor, OutboxDbTransactionInterceptor>();
            services.AddSingleton<IInterceptor, OutboxSaveChangesInterceptor>();
        });

        return builder;
    }
}
