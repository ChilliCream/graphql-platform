using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record PlanNodeEmissionInfo(
    StepIdentityInfo Step,
    string? Text,
    PlanNodeRejectionInfo? Rejection = null)
{
    public EquatableArray<DiagnosticInfo> BindingErrors { get; init; }

    public bool IsBlockedByReportedError { get; init; }

    public string? RejectedText { get; init; }
}
