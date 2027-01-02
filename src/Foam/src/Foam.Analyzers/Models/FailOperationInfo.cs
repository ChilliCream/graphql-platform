namespace Foam.Analyzers.Models;

internal sealed record FailOperationInfo(LocationInfo Location, string? Type) : PlanOperationInfo(Location)
{
    public ErrorTypeInfo? ErrorType { get; init; }

    public string? ConversionType { get; init; }

    public string? MappedSourceBinding { get; init; }

    public string? Source { get; init; }

    public string? ObservedErrorType { get; init; }

    public override PlanOperationKind Kind => PlanOperationKind.Fail;

    public override string? OperationType => ConversionType ?? Type;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitFail(this, argument);
}
