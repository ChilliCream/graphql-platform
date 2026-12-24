namespace Foam.Analyzers.Models;

internal sealed record PlanCallInfo(StepIdentityInfo Step, string? ExternAlias, PlanDependencyInfo Dependencies)
{
    public bool IsReferenced { get; init; }

    public string? ImportedMetadataName { get; init; }

    public string? ImportedTypeName { get; init; }

    public bool HasUnresolvedFactoryType { get; init; }

    public bool OmitTypeArgumentsExample { get; init; }

    public bool IsInvalid { get; init; }

    public bool IsSynchronous { get; init; }

    /// <summary>
    /// Whether the step can return an error, also one that its contract does not name.
    /// </summary>
    public bool CanFail { get; init; }

    public bool HasUnsubstitutedChildResult { get; init; }
}
