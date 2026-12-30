using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record UnknownOperationInfo(
    LocationInfo Location,
    string DescriptorId,
    EquatableArray<string> Arguments) : PlanOperationInfo(Location)
{
    public bool MissingMapErrorSwitchType { get; init; }

    public DiagnosticInfo? RejectionDiagnostic { get; init; }

    public override PlanOperationKind Kind => PlanOperationKind.Unknown;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitUnknown(this, argument);
}
