namespace Foam.Analyzers.Models;

internal sealed record DeclarationInfo(RecordInfo Shape, StepContract Contract, PlanBodyInfo? Body);
