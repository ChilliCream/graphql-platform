using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record UsingOperationInfo(
    LocationInfo Location,
    EquatableArray<PlanOperationInfo> Operands,
    string Binding,
    string? ReleaseBinding = null) : PlanOperationInfo(Location)
{
    public override PlanOperationKind Kind => PlanOperationKind.Using;

    public override EquatableArray<PlanOperationInfo> Children => Operands;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitUsing(this, argument);
}
