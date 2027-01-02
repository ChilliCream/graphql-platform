using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record PlanAnalysisInfo(RecordGenerationInfo Output, EquatableArray<DiagnosticInfo> Diagnostics)
{
    public EquatableArray<StepIdentityInfo> CheckedPrivateBodies { get; init; }

    public EquatableArray<(StepIdentityInfo Owner, CountedAnswerInfo Answer)> PrivateAnswers { get; init; }

    public EquatableArray<DiagnosticInfo> RejectedOwnerDiagnostics { get; init; }
}
