namespace Foam.Analyzers.Models;

internal sealed record RoundLimitedRecordGenerationInfo(
    RecordInfo Shape,
    StepContract Contract,
    DiagnosticInfo GroupDiagnostic) : RecordGenerationInfo(Shape, Contract);
