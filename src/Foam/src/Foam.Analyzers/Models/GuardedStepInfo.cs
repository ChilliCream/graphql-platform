namespace Foam.Analyzers.Models;

/// <summary>
/// A step of the project that requires a condition.
/// </summary>
/// <param name="Namespace">The namespace of the step.</param>
/// <param name="Declaration">The header of another part of the record.</param>
/// <param name="Type">The qualified name of the step with its type parameters.</param>
/// <param name="TypeParameters">The type parameters, or null when the step has none.</param>
/// <param name="CanHaveMember">Whether the name <c>Assume</c> is free in the record.</param>
internal sealed record GuardedStepInfo(
    string Namespace,
    string Declaration,
    string Type,
    string? TypeParameters,
    bool CanHaveMember)
{
    public StepGroupInfo? Group { get; init; }

    public bool CanHaveExtension { get; init; }
}
