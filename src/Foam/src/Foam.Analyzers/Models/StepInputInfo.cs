using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record StepInputInfo(
    string Name,
    string Type,
    string? Default,
    string? ChildValue,
    EquatableArray<string> Requires)
{
    public EquatableArray<string> Ensures { get; init; }

    /// <summary>
    /// Gets the type parameters whose type arguments are facts that the caller must establish.
    /// </summary>
    public EquatableArray<string> OpenRequires { get; init; }

    /// <summary>
    /// Gets the type parameters whose type arguments are facts that the step establishes.
    /// </summary>
    public EquatableArray<string> OpenEnsures { get; init; }

    /// <summary>
    /// Gets the facts that depend on the answer of the step. They do not hold after success alone.
    /// </summary>
    public EquatableArray<AnswerProofInfo> AnswerProofs { get; init; }

    public bool HasOpenConditions
        => OpenRequires.Count != 0 || OpenEnsures.Count != 0 || AnswerProofs.Any(static proof => proof.IsOpen);

    public bool HasConditions
        => Requires.Count != 0 || Ensures.Count != 0 || AnswerProofs.Count != 0 || HasOpenConditions;

    public bool IsChild => ChildValue is not null;

    public (uint Low, uint Middle, uint High, int Flags)? DecimalDefault { get; init; }

    public bool IsScalar { get; init; }

    public FlowTypeInfo? StaticType { get; init; }

    /// <summary>
    /// The input has the type of the child's value, which only the linked plan can make certain.
    /// </summary>
    public bool HasUncertainChildType { get; init; }

    public FlowTypeInfo? ChildResultType { get; init; }
}
