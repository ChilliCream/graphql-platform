using System.Collections.Immutable;

namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>
/// A connector declared for a generated source schema.
/// </summary>
public abstract record ConnectorDefinition(
    SourceSchemaInfo SourceSchema,
    ImmutableArray<ConnectorRequirement> Requirements);
