namespace Foam.Analyzers.Models;

internal sealed record FailureReadOperationInfo(LocationInfo Location, string Binding) : PlanOperationInfo(Location)
{
    public string? MappedSourceBinding { get; init; }

    public override PlanOperationKind Kind => PlanOperationKind.FailureRead;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitFailureRead(this, argument);
}
