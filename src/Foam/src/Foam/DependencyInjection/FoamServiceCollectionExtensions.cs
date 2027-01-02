using Foam;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Registers Foam services with dependency injection.
/// </summary>
public static class FoamServiceCollectionExtensions
{
    /// <summary>
    /// Registers a singleton step runtime and a scoped step executor.
    /// </summary>
    public static IFoamBuilder AddFoam(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<StepRuntime>();
        services.TryAddScoped<IStepExecutor>(static provider => new StepExecutor(
            provider.GetRequiredService<StepRuntime>(),
            provider));

        return new FoamBuilder(services);
    }

    private sealed class FoamBuilder(IServiceCollection services) : IFoamBuilder
    {
        public IServiceCollection Services { get; } = services;
    }
}
