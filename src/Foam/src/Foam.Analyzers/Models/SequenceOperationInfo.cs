using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record SequenceOperationInfo(
    LocationInfo Location,
    EquatableArray<PlanOperationInfo> Operands = default) : PlanOperationInfo(Location)
{
    public override PlanOperationKind Kind => PlanOperationKind.Sequence;

    public override EquatableArray<PlanOperationInfo> Children => Operands;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitSequence(this, argument);
}
