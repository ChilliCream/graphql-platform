using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>
/// An HTTP header with an optional value template or incoming header name.
/// </summary>
public sealed record HttpHeaderDefinition(
    string Name,
    ConnectorMapping<MappingTemplateNode>? Value,
    string? From);
