using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record WhenAllOperationInfo(
    LocationInfo Location,
    EquatableArray<PlanOperationInfo> Branches,
    string? Type) : PlanOperationInfo(Location)
{
    public override PlanOperationKind Kind => PlanOperationKind.WhenAll;

    public override EquatableArray<PlanOperationInfo> Children => Branches;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitWhenAll(this, argument);
}
