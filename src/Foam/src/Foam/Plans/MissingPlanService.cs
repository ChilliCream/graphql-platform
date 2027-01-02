using System.Collections.Immutable;

namespace Foam;

/// <summary>
/// A missing service registration and the calls that require it.
/// </summary>
public sealed class MissingPlanService
{
    internal MissingPlanService(Type serviceType, ImmutableArray<PlanServiceSite> steps)
    {
        ServiceType = serviceType;
        Steps = steps;
    }

    /// <summary>
    /// The exact type used to check the service registration.
    /// </summary>
    public Type ServiceType { get; }

    /// <summary>
    /// The calls that require the service.
    /// </summary>
    public ImmutableArray<PlanServiceSite> Steps { get; }
}
