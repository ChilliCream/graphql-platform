using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record ChoiceOperationInfo(
    LocationInfo Location,
    EquatableArray<PlanOperationInfo> Operands,
    ValueReference? Name = null,
    string? Binding = null,
    ValueExpressionInfo? Projection = null) : PlanOperationInfo(Location)
{
    /// <summary>
    /// The variable that the condition is, as <c>name</c> or <c>!name</c>. It is null for every other condition.
    /// </summary>
    public (ValueReference Name, bool IsNegated)? Test { get; init; }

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
