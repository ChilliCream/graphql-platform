using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// What selects an arm of a switch: its pattern together with its guard.
/// </summary>
internal sealed record SwitchArmTestInfo(TextSpan Span)
{
    // The guard with its keyword. Empty for an arm without one.
    public TextSpan Guard { get; init; }

    /// <summary>
    /// The test proves nothing by itself, as in an arm that takes every value that the arms before it leave.
    /// </summary>
    public bool IsEmpty { get; init; }

    /// <summary>
    /// The arms before this one whose failure can change what is known about null here.
    /// </summary>
    public EquatableArray<int> Before { get; init; }

    /// <summary>
    /// The guards that lead to this arm of an error switch mean nothing without the patterns of their arms.
    /// </summary>
    public bool NeedsErrorPatterns { get; init; }

    // The variables that the pattern and the guard declare outside their lambdas.
    public EquatableArray<ConditionVariableInfo> Variables { get; init; }

    // The identifiers of the pattern and the guard that can name a variable or a type, in document order.
    public EquatableArray<ConditionUseInfo> Uses { get; init; }
}
