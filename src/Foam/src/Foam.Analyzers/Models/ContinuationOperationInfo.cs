using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record ContinuationOperationInfo(
    PlanOperationKind OperationKind,
    LocationInfo Location,
    EquatableArray<PlanOperationInfo> Operands,
    string? Binding = null) : PlanOperationInfo(Location)
{
    public bool IsTupleBinding { get; init; }

    public ContinuationOperandsInfo? AuthoredOperands { get; init; }

    public override PlanOperationKind Kind => OperationKind;

    public override EquatableArray<PlanOperationInfo> Children => Operands;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitContinuation(this, argument);
}
