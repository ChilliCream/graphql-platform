using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// What lowering reads from a switch. The expression is the whole switch, which lowering copies around its arms.
/// </summary>
internal sealed record SwitchOperandsInfo(OperandInfo Expression, SelectorInfo Subject)
{
    public TextSpan Keyword { get; init; }

    public int SubjectFirstTokenEnd { get; init; }

    // The subject of an error switch without its parentheses.
    public string? UnwrappedSubject { get; init; }

    // The result expression of each arm.
    public EquatableArray<TextSpan> Results { get; init; }

    // The test of each arm.
    public EquatableArray<SwitchArmTestInfo> Tests { get; init; }

    // The variables that the subject declares outside its lambdas.
    public EquatableArray<ConditionVariableInfo> SubjectVariables { get; init; }

    // The identifiers of the subject that can name a variable or a type, in document order.
    public EquatableArray<ConditionUseInfo> SubjectUses { get; init; }
}
