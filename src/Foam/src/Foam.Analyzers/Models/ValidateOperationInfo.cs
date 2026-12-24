using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record ValidateOperationInfo(
    LocationInfo Location,
    EquatableArray<PlanOperationInfo> Branches,
    string? Type,
    ErrorTypeInfo Error) : PlanOperationInfo(Location)
{
    public override PlanOperationKind Kind => PlanOperationKind.Validate;

    public override EquatableArray<PlanOperationInfo> Children => Branches;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitValidate(this, argument);
}
