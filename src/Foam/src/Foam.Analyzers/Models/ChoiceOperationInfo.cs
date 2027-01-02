using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

internal sealed record ChoiceOperationInfo(
    LocationInfo Location,
    EquatableArray<PlanOperationInfo> Operands,
    ValueReference? Name = null,
    string? Binding = null,
    ValueExpressionInfo? Projection = null) : PlanOperationInfo(Location)
{
    /// <summary>
    /// The answers that follow from the condition in each branch. It is empty when the condition decides none.
    /// </summary>
    public EquatableArray<AnswerTestInfo> Tests { get; init; }

    public EquatableArray<NullTestInfo> NullTests { get; init; }

    /// <summary>
    /// The operands of <c>&amp;&amp;</c> and <c>||</c> whose types only the plan knows. The tests count only when each
    /// of them is a <c>bool</c>.
    /// </summary>
    public EquatableArray<TextSpan> UnresolvedOperands { get; init; }

    public string? FailureBinding { get; init; }

    /// <summary>
    /// The variables that the condition declares. They stay in scope after the choice.
    /// </summary>
    public EquatableArray<ProjectionOperationInfo> ConditionVariables { get; init; }

    public EquatableArray<ErrorPatternInfo> ErrorPatterns { get; init; }

    public LocationInfo? NonExhaustiveErrorSwitch { get; init; }

    public ConditionalOperandsInfo? ConditionalOperands { get; init; }

    public SwitchOperandsInfo? SwitchOperands { get; init; }

    public override PlanOperationKind Kind => PlanOperationKind.Choice;

    public override EquatableArray<PlanOperationInfo> Children => Operands;

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitChoice(this, argument);
}
