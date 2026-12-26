using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// What lowering reads from a conditional expression.
/// </summary>
internal sealed record ConditionalOperandsInfo(OperandInfo Condition, TextSpan WhenTrue, TextSpan WhenFalse)
{
    /// <summary>
    /// The semantic read found that the condition can be <c>dynamic</c>, so C# can test its value at run time.
    /// </summary>
    public bool IsDynamic { get; init; }

    // The tested value of a condition that is an `is` pattern.
    public SelectorInfo? PatternSubject { get; init; }

    // Whether C# can decide the condition with `operator true`, because its type is not known to convert to bool.
    public bool UsesTrueOperator { get; init; }

    // The value of a constant condition. The branch for the other value never runs.
    public bool? Constant { get; init; }

    // The variables the condition declares outside its lambdas.
    public EquatableArray<ConditionVariableInfo> Variables { get; init; }

    // The identifiers of the condition that can name a variable or a type, in document order.
    public EquatableArray<ConditionUseInfo> Uses { get; init; }
}
