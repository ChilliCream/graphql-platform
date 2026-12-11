using HotChocolate.Fusion.ApolloFederation;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// Records the HTTP connector kind on a connector schema so the composer can surface it in
/// <c>@fusion__schema_metadata(kind:)</c> in the merged execution schema.
/// </summary>
internal static class StampHttpConnectorKind
{
    private const string HttpKind = "Http";

    /// <summary>
    /// Stamps the connector kind onto the schema's feature collection. A subsequent call replaces
    /// the previously recorded kind.
    /// </summary>
    /// <param name="schema">
    /// The mutable schema definition to stamp in place.
    /// </param>
    public static void Apply(MutableSchemaDefinition schema)
    {
        schema.Features.Set(new ConnectorKindMetadata(HttpKind));
    }
}
