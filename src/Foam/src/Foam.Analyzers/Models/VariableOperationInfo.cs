namespace Foam.Analyzers.Models;

internal sealed record VariableOperationInfo(LocationInfo Location, ValueReference? Name) : PlanOperationInfo(Location)
{
    public override PlanOperationKind Kind => PlanOperationKind.Variable;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitVariable(this, argument);
}
