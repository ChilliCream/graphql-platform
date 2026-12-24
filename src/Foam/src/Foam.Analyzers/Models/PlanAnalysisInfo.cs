using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record PlanAnalysisInfo(RecordGenerationInfo Output, EquatableArray<DiagnosticInfo> Diagnostics);
