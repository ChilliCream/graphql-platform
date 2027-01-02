using Microsoft.CodeAnalysis.Text;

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

    /// <summary>
    /// The expression or the pattern variable whose type depends on the value of a step, so only the linked plan can read
    /// it.
    /// </summary>
    public TextSpan? LinkedSource { get; init; }

    /// <summary>
    /// The call of a method whose answer the variable names.
    /// </summary>
    public TextSpan? AnswerCall { get; init; }

    public ValueReference? ResultCheckSubject { get; init; }

    public override PlanOperationKind Kind => OperationKind;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitProjection(this, argument);
}
