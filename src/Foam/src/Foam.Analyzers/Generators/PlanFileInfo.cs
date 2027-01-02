using System.Collections.Immutable;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Contains the lowered statements, mapped helpers, and lexical scope for a generated plan.
/// </summary>
internal sealed record PlanFileInfo(
    RecordGenerationInfo Record,
    PlanNodeSourceInfo Source,
    string Owner,
    LoweredNode Root)
{
    public ImmutableArray<string> ExternAliases { get; init; }
    public ImmutableArray<string> Variables { get; init; }
    public ImmutableArray<string> Statements { get; init; }
    public ImmutableArray<PlanHelperInfo> Helpers { get; init; }
    public string? AssumeMethod { get; init; }
    public string? BindMethod { get; init; }
    public ImmutableArray<string> CompiledStatements { get; init; }
    public bool HasCompiledMethod => !CompiledStatements.IsDefault;
    public ImmutableArray<string> CompiledMembers { get; init; }
    public ImmutableArray<CompiledSiteField> CompiledSiteFields { get; init; }
}
