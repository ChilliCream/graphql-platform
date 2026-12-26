using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record InspectionInfo(DeclarationInfo? Declaration, EquatableArray<DiagnosticInfo> Diagnostics)
    : SyntaxInfo
{
    public StepContract? InvalidContract { get; init; }
}
