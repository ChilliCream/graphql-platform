using System.Collections.Immutable;
using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>A named HTTP source scoped to an authored schema.</summary>
public sealed record HttpSourceDefinition(
    string Origin,
    string Name,
    ConnectorMapping<MappingTemplateNode> BaseUrl)
{
    public ImmutableArray<HttpHeaderDefinition> Headers { get; init; } = [];
    public ConnectorMapping<IValueSelectionNode>? PathSegments { get; init; }
    public ConnectorMapping<IValueSelectionNode>? QueryParams { get; init; }
    public ConnectorMapping<IValueSelectionNode>? IsSuccess { get; init; }
    public ConnectorErrorDefinition? Errors { get; init; }
}

/// <summary>An HTTP header with an optional value template or incoming header name.</summary>
public sealed record HttpHeaderDefinition(
    string Name,
    ConnectorMapping<MappingTemplateNode>? Value,
    string? From);

/// <summary>The optional value selections for an HTTP error.</summary>
public sealed record ConnectorErrorDefinition(
    ConnectorMapping<IValueSelectionNode>? Message,
    ConnectorMapping<IValueSelectionNode>? Extensions);
