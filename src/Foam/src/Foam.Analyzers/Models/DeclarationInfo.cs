using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record DeclarationInfo(RecordInfo Shape, StepContract Contract, PlanBodyInfo? Body)
{
    public EquatableArray<(int Index, DeclarationInfo Declaration)> PrivateConstructions { get; init; }
}
