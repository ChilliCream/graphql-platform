using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// What selects an arm of a switch: its pattern together with its guard.
/// </summary>
internal sealed record SwitchArmTestInfo(TextSpan Span)
{
    /// <summary>
    /// The test proves nothing by itself, as in an arm that takes every value that the arms before it leave.
    /// </summary>
    public bool IsEmpty { get; init; }

    /// <summary>
    /// The arm can take a value that is null, so the arms after it can know that the value is not null.
    /// </summary>
    public bool CanTakeNull { get; init; }

    // The variables that the pattern and the guard declare outside their lambdas.
    public EquatableArray<ConditionVariableInfo> Variables { get; init; }

    // The identifiers of the pattern and the guard that can name a variable or a type, in document order.
    public EquatableArray<ConditionUseInfo> Uses { get; init; }
}
