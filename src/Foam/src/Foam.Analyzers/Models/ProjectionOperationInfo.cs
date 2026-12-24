namespace Foam.Analyzers.Models;

internal sealed record ProjectionOperationInfo(
    PlanOperationKind OperationKind,
    LocationInfo Location,
    ValueReference? Name,
    string? Binding,
    ValueExpressionInfo? Projection) : PlanOperationInfo(Location)
{
    // The value of a let or select clause, which lowering copies.
    public OperandInfo? ValueOperand { get; init; }

    public override PlanOperationKind Kind => OperationKind;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitProjection(this, argument);
}
