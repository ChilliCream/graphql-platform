using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// The portion of a checked declaration that affects generated code.
/// </summary>
internal record RecordGenerationInfo(RecordInfo Shape, StepContract Contract, PlanOperationInfo? Plan = null)
{
    public EquatableArray<DiagnosticInfo> BindingErrors { get; init; }

    public PlanNodeSourceInfo? Authored { get; init; }

    public EquatableArray<CountedAnswerInfo> CountedAnswers { get; init; }

    public EquatableArray<int> SelectedSteps { get; init; }
}
