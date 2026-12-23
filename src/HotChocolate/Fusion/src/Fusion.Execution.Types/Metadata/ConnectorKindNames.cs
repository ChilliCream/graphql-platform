namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>
/// Provides the names of the well-known source schema connector kinds.
/// </summary>
public static class ConnectorKindNames
{
    /// <summary>
    /// The connector kind of source schemas that implement the
    /// Apollo Federation subgraph protocol.
    /// </summary>
    public const string ApolloFederation = "ApolloFederation";

    /// <summary>
    /// The connector kind for HTTP requests.
    /// </summary>
    public const string Http = "Http";

    /// <summary>
    /// The connector kind for mapped values.
    /// </summary>
    public const string Map = "Map";
}
