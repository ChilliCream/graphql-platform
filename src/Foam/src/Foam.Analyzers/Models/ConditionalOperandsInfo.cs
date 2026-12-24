using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// What lowering reads from a conditional expression.
/// </summary>
internal sealed record ConditionalOperandsInfo(OperandInfo Condition, TextSpan WhenTrue, TextSpan WhenFalse)
{
    // The tested value of a condition that is an `is` pattern.
    public SelectorInfo? PatternSubject { get; init; }

    // The value of a constant condition. The branch for the other value never runs.
    public bool? Constant { get; init; }

    // The variables the condition declares outside its lambdas.
    public EquatableArray<ConditionVariableInfo> Variables { get; init; }

    // The identifiers of the condition that can name a variable or a type, in document order.
    public EquatableArray<ConditionUseInfo> Uses { get; init; }
}
