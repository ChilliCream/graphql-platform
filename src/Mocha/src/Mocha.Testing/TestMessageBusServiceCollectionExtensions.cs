using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mocha.Testing;

/// <summary>
/// Provides test registrations for the message bus.
/// </summary>
public static class TestMessageBusServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the unkeyed <see cref="IMessageBus"/> with one recording bus per service provider.
    /// Call after any production bus registrations.
    /// </summary>
    public static IServiceCollection AddTestMessageBus(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<TestMessageBus>();
        services.RemoveAll<IMessageBus>();
        services.AddSingleton<IMessageBus>(sp => sp.GetRequiredService<TestMessageBus>());
        return services;
    }
}
