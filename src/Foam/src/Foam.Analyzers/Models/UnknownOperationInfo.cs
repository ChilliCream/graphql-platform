using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record UnknownOperationInfo(
    LocationInfo Location,
    string DescriptorId,
    EquatableArray<string> Arguments) : PlanOperationInfo(Location)
{
    public string? ConditionNameCollision { get; init; }

    public (string Reason, string? Factory)? HandwrittenConstructorRejection { get; init; }

    public bool MissingMapErrorSwitchType { get; init; }

    public bool HasFailingPattern { get; init; }

    public (string Type, string Name)? FailingFrom { get; init; }

    public override PlanOperationKind Kind => PlanOperationKind.Unknown;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitUnknown(this, argument);
}
