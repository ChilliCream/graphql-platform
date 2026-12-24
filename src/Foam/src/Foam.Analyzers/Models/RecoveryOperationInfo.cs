using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record RecoveryOperationInfo(
    LocationInfo Location,
    EquatableArray<PlanOperationInfo> Operands,
    (string Name, LocationInfo Location) Handler) : PlanOperationInfo(Location)
{
    public string? Binding { get; init; }

    public bool IsWrapperDiagnosticSuppressed { get; init; }

    // The body of a whole-error MapError handler, which lowering copies.
    public OperandInfo? HandlerOperand { get; init; }

    public override PlanOperationKind Kind => PlanOperationKind.Fallback;

    public override EquatableArray<PlanOperationInfo> Children => Operands;

    public string Source { get; init; } = "";

    public string FallbackExpression { get; init; } = "";

    public string? SourceCode { get; init; }

    public string? FallbackCode { get; init; }

    public string ErrorParameter { get; init; } = "error";

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitRecovery(this, argument);
}
