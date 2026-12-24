namespace Foam.Analyzers.Models;

internal sealed record HandwrittenCallOperationInfo(LocationInfo Location, string? Name, string Type)
    : PlanOperationInfo(Location)
{
    public override PlanOperationKind Kind => PlanOperationKind.HandwrittenCall;

    public override string? OperationType => Type;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitHandwrittenCall(this, argument);
}
