using System.Collections.Immutable;
using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>
/// A named HTTP source scoped to an authored schema.
/// </summary>
public sealed record HttpSourceDefinition(
    string Origin,
    string Name,
    ConnectorMapping<MappingTemplateNode> BaseUrl)
{
    public ImmutableArray<HttpHeaderDefinition> Headers { get; init; } = [];
    public ConnectorMapping<MappingTemplateNode>? PathSegments { get; init; }
    public ConnectorMapping<MappingTemplateNode>? QueryParams { get; init; }
    public string? IsSuccess { get; init; }
    public ConnectorErrorDefinition? Errors { get; init; }
}
