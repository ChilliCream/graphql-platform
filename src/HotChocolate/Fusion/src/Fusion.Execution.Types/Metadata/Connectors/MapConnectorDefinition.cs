using System.Collections.Immutable;
using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>
/// A connector that maps a value from its requirements.
/// </summary>
public sealed record MapConnectorDefinition(
    SourceSchemaInfo SourceSchema,
    string Origin,
    string Coordinate,
    ImmutableArray<ConnectorRequirement> Requirements,
    ConnectorMapping<IValueSelectionNode> Selection)
    : ConnectorDefinition(SourceSchema, Origin, Coordinate, Requirements);
