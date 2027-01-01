using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record PlanBodyInfo(
    LocationInfo Location,
    EquatableArray<FactoryImportInfo> Imports,
    PlanOperationInfo Root,
    int CallCount) : SyntaxInfo
{
    public bool ErrorNameTaken { get; init; }

    public bool HasUnresolvedForEach { get; init; }

    /// <summary>
    /// Whether the type of a projected value depends on the value of a step. Only a check needs that type.
    /// </summary>
    public bool HasUnresolvedValues { get; init; }

    /// <summary>
    /// Whether the plan tests the answer of a method that can prove a fact.
    /// </summary>
    public bool HasAnswerCalls { get; init; }

    public EquatableArray<ClosedAnswerInfo> ClosedAnswers { get; init; }

    public bool HasUnresolvedTypes => HasUnresolvedForEach || HasUnresolvedValues;

    public EquatableArray<StepInputInfo> CapturedInputs { get; init; }

    public EquatableArray<int> ParameterOffsets { get; init; }

    public EquatableArray<ValueWrite> Writes { get; init; }

    public EquatableArray<string> BaseTypes { get; init; }

    public PlanNodeSourceInfo? Authored { get; init; }

    public LocationInfo ValueLocation { get; init; }
}
