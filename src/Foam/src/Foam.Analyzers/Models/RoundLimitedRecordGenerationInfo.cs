namespace Foam.Analyzers.Models;

internal sealed record RoundLimitedRecordGenerationInfo(RecordInfo Shape, StepContract Contract)
    : RecordGenerationInfo(Shape, Contract);
