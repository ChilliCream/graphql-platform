namespace Foam.Analyzers.Models;

/// <summary>
/// Identifies a wrapper selected by its name.
/// </summary>
internal sealed record ExtensionBindingInfo(StepIdentityInfo? Target, ConstructedCallInfo? ConstructedTypes = null)
{
    public static ExtensionBindingInfo Unresolved { get; } = new(Target: null);

    /// <summary>
    /// Gets the error type that a bound <c>Retry</c> of Foam.Resilience runs its child again for.
    /// </summary>
    public ErrorTypeInfo? RetriedError { get; init; }
}
