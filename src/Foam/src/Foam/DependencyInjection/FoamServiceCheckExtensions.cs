using Foam;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Adds the opt-in check of the services that steps need.
/// </summary>
public static class FoamServiceCheckExtensions
{
    /// <summary>
    /// Checks when the host starts that the services needed by the application's steps are registered.
    /// The check runs in every environment, before any hosted service starts, and resolves none of the services.
    /// Without a host nothing is checked.
    /// </summary>
    /// <param name="builder">The builder returned by <c>AddFoam</c>.</param>
    /// <param name="steps">
    /// Adds the steps of an assembly to the check. Generated code passes this argument.
    /// Passing the same delegate again has no effect.
    /// </param>
    /// <returns>The same builder.</returns>
    /// <remarks>
    /// Starting the host throws an <see cref="InvalidOperationException"/> if a service is not registered,
    /// if the service provider cannot check registrations, or if no call supplied any steps.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is null.</exception>
    public static IFoamBuilder ValidateOnStart(this IFoamBuilder builder, Action<ServiceCheck>? steps = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var services = builder.Services;
        var lists =
            services
                .FirstOrDefault(static descriptor => descriptor.ServiceType == typeof(StartupStepLists))
                ?.ImplementationInstance as StartupStepLists;
        if (lists is null)
        {
            lists = new StartupStepLists();
            services.AddSingleton(lists);
        }

        if (steps is not null)
        {
            lists.Add(steps);
        }

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, StartupServiceCheck>());
        return builder;
    }
}
