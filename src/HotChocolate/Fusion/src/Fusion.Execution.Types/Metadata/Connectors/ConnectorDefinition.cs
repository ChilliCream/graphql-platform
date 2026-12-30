using System.Collections.Immutable;

namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>
/// A connector declared for a generated source schema.
/// </summary>
/// <param name="SourceSchema">The generated source schema.</param>
/// <param name="Origin">The authored source schema name.</param>
/// <param name="Coordinate">
/// The connector coordinate, <c>Type.field#index</c> for a connector on a field or
/// <c>Type#index</c> for a connector on a type. The index is the connector's position on the
/// field or type.
/// </param>
/// <param name="Requirements">The connector's input requirements.</param>
public abstract record ConnectorDefinition(
    SourceSchemaInfo SourceSchema,
    string Origin,
    string Coordinate,
    ImmutableArray<ConnectorRequirement> Requirements)
{
    /// <summary>
    /// The Apollo <c>@connect</c> ID, or <c>null</c> when the connector declares no ID.
    /// </summary>
    public string? Label { get; init; }
}
