using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

internal sealed record WhenOperationInfo(LocationInfo Location, EquatableArray<PlanOperationInfo> Operands)
    : PlanOperationInfo(Location)
{
    public OperandInfo? ConditionOperand { get; init; }

    public EquatableArray<NullTestInfo> NullTests { get; init; }

    public EquatableArray<TextSpan> UnresolvedOperands { get; init; }

    public override PlanOperationKind Kind => PlanOperationKind.When;

    public override EquatableArray<PlanOperationInfo> Children => Operands;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitWhen(this, argument);
}
