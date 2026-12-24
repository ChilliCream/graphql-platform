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

    public bool IsChild => ChildValue is not null;

    public bool IsScalar { get; init; }

    public FlowTypeInfo? StaticType { get; init; }

    public FlowTypeInfo? ChildResultType { get; init; }
}
