using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record FinallyOperationInfo(LocationInfo Location, EquatableArray<PlanOperationInfo> Operands)
    : PlanOperationInfo(Location)
{
    public override PlanOperationKind Kind => PlanOperationKind.Finally;

    public override EquatableArray<PlanOperationInfo> Children => Operands;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitFinally(this, argument);
}
