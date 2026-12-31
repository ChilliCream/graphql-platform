using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mocha.Testing;

/// <summary>
/// Adds the message bus test harness to a service collection.
/// </summary>
public static class MessageBusTestHarnessServiceCollectionExtensions
{
    /// <summary>
    /// Adds the <see cref="MessageBusTestHarness"/> next to the message bus of the host, before or
    /// after the bus is added and without replacing its transport. Repeated calls configure the
    /// same harness.
    /// </summary>
    /// <param name="services">The service collection of the host.</param>
    /// <param name="configure">Configures the harness, or <c>null</c> to configure nothing.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddMessageBusTestHarness(
        this IServiceCollection services,
        Action<MessageBusTestHarnessOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var registered = services.FirstOrDefault(
            d => d.ServiceType == typeof(MessageBusTestHarnessOptions));

        if (registered?.ImplementationInstance is not MessageBusTestHarnessOptions options)
        {
            options = new MessageBusTestHarnessOptions();
            services.AddSingleton(options);
        }

        configure?.Invoke(options);

        services.AddMessageBus().AddDiagnosticEventListener<HarnessListener>();
        services.TryAddSingleton<HarnessRecorder>();
        services.TryAddSingleton<HarnessBusLifetime>();
        services.TryAddSingleton(
            static sp => new MessageBusTestHarness(sp, sp.GetRequiredService<HarnessRecorder>()));

        return services;
    }
}
