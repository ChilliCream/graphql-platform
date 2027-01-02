using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record ResultCallOperationInfo(
    LocationInfo Location,
    string ResultType,
    string ItemType,
    FlowTypeInfo? ItemStaticType,
    EquatableArray<ErrorTypeInfo> Errors) : PlanOperationInfo(Location)
{
    public override PlanOperationKind Kind => PlanOperationKind.ResultCall;

    public bool HasRejectedOutcome { get; init; }

    public bool HasOpenOutcomeErrors { get; init; }

    public override string OperationType => ResultType;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitResultCall(this, argument);
}
