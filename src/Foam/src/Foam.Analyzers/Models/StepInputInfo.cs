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

    public bool HasOpenConditions => OpenRequires.Count != 0 || OpenEnsures.Count != 0;

    public bool IsChild => ChildValue is not null;

    public bool IsScalar { get; init; }

    public FlowTypeInfo? StaticType { get; init; }

    public FlowTypeInfo? ChildResultType { get; init; }
}
