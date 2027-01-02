using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record IfNullOperationInfo(LocationInfo Location, EquatableArray<PlanOperationInfo> Operands)
    : PlanOperationInfo(Location)
{
    public override PlanOperationKind Kind => PlanOperationKind.IfNull;

    public override EquatableArray<PlanOperationInfo> Children => Operands;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitIfNull(this, argument);
}
