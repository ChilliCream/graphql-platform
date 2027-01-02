using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

internal sealed record ForEachOperationInfo(
    LocationInfo Location,
    EquatableArray<PlanOperationInfo> Operands,
    string Binding,
    string? ItemType,
    FlowTypeInfo? ItemStaticType,
    string? BodyType,
    string SourceText,
    OperandInfo SourceOperand) : PlanOperationInfo(Location)
{
    public OperandInfo? LimitOperand { get; init; }

    /// <summary>
    /// The item type that the semantic read supplied for the loop.
    /// </summary>
    public ComputedPlanTypeInfo? ComputedItemType { get; init; }

    public TextSpan? LinkedSource { get; init; }

    public ValueReference? SourceBinding { get; init; }

    /// <summary>
    /// The static type of the item follows from declared types alone.
    /// </summary>
    public bool HasDeclaredItemType { get; init; }

    public bool IsParallel { get; init; }

    public override PlanOperationKind Kind
        => IsParallel ? PlanOperationKind.ParallelForEach : PlanOperationKind.ForEach;

    public override EquatableArray<PlanOperationInfo> Children => Operands;

    public override string? OperationType => ItemType;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitForEach(this, argument);
}
