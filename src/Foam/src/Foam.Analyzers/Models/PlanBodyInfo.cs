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

    public EquatableArray<ValueWrite> Writes { get; init; }

    public EquatableArray<string> BaseTypes { get; init; }

    public PlanNodeSourceInfo? Authored { get; init; }

    public LocationInfo ValueLocation { get; init; }
}
