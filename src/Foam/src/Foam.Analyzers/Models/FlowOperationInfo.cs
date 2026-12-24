using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// A node that analysis creates and that no operation of the inspector matches, or that waits for its operation.
/// </summary>
internal sealed record FlowOperationInfo() : PlanOperationInfo(default(LocationInfo))
{
    public override PlanOperationKind Kind => FlowKind;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitFlow(this, argument);

    public static FlowOperationInfo Create(
        PlanOperationKind kind,
        string? name,
        EquatableArray<PlanOperationInfo> children)
        => new()
        {
            FlowKind = kind,
            FlowName = name,
            FlowChildren = children
        };
}
