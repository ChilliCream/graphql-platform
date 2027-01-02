using Microsoft.Extensions.DependencyInjection;

namespace Foam;

/// <summary>
/// Provides access to the service collection used to configure Foam.
/// </summary>
public interface IFoamBuilder
{
    /// <summary>
    /// The service collection containing the Foam registrations.
    /// </summary>
    IServiceCollection Services { get; }
}
