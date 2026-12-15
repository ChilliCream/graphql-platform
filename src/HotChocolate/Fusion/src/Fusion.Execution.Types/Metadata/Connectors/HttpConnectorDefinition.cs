using System.Collections.Immutable;
using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>
/// The HTTP connector attached to a field or an internal lookup type.
/// </summary>
public sealed record HttpConnectorDefinition(
    SourceSchemaInfo SourceSchema,
    ImmutableArray<ConnectorRequirement> Requirements,
    string Method,
    ConnectorMapping<MappingTemplateNode> Route,
    ConnectorMapping<IValueSelectionNode> Selection)
    : ConnectorDefinition(SourceSchema, Requirements)
{
    public string? Source { get; init; }
    public ImmutableArray<HttpHeaderDefinition> Headers { get; init; } = [];
    public ConnectorMapping<IValueSelectionNode>? Body { get; init; }
    public ConnectorMapping<MappingTemplateNode>? QueryParams { get; init; }
    public ConnectorMapping<MappingTemplateNode>? PathSegments { get; init; }
    public string? IsSuccess { get; init; }
    public ConnectorErrorDefinition? Errors { get; init; }
    public string? BatchArgument { get; init; }
    public ConnectorMapping<IValueSelectionNode>? BatchKey { get; init; }
    public int? BatchMaxSize { get; init; }
}
