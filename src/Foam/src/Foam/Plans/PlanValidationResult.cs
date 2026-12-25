using System.Collections.Immutable;

namespace Foam;

/// <summary>
/// The result of checking a plan's service registrations without resolving the services.
/// </summary>
public sealed class PlanValidationResult
{
    internal PlanValidationResult(
        bool isAvailable,
        ImmutableArray<MissingPlanService> missingServices,
        ImmutableArray<PlanServiceSite> uncheckedSteps)
    {
        IsAvailable = isAvailable;
        MissingServices = missingServices;
        UncheckedSteps = uncheckedSteps;
    }

    /// <summary>
    /// Whether the provider supports checking service registrations.
    /// </summary>
    public bool IsAvailable { get; }

    /// <summary>
    /// The missing service registrations, grouped by service type.
    /// </summary>
    public ImmutableArray<MissingPlanService> MissingServices { get; }

    /// <summary>
    /// Sites whose service dependencies are not fully declared, in reporting order. Each step type
    /// and location pair appears once, including when the location is unknown. Empty if validation
    /// was unavailable.
    /// </summary>
    public ImmutableArray<PlanServiceSite> UncheckedSteps { get; }

    /// <summary>
    /// Throws a single exception if registration checks were unavailable, any required service is missing,
    /// or any call's requirements are not fully declared.
    /// </summary>
    /// <remarks>
    /// This check is strict: a plan may still run even when one of its calls cannot be checked,
    /// for example when the child dispatch of an imported handwritten wrapper whose contract declares the child
    /// is unchecked.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The plan's service registrations could not be verified.</exception>
    public void ThrowIfInvalid()
    {
        if (!IsAvailable || !MissingServices.IsEmpty || !UncheckedSteps.IsEmpty)
        {
            throw ThrowHelper.InvalidPlanServices(this);
        }
    }
}
