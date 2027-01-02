using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record ProvideOperationInfo(
    LocationInfo Location,
    ValueReference? Name,
    string? Type,
    EquatableArray<PlanOperationInfo> Operands) : PlanOperationInfo(Location)
{
    public string? Source { get; init; }

    public OperandInfo? ResourceOperand { get; init; }

    public override PlanOperationKind Kind => PlanOperationKind.Provide;

    public override string? OperationType => Type;

    public override EquatableArray<PlanOperationInfo> Children => Operands;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitProvide(this, argument);
}
