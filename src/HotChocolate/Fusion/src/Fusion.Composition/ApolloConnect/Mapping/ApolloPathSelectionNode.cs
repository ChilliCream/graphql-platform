namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// An item made of a path without an alias.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Kind">How the result of the path is placed in the output.</param>
/// <param name="Path">The path.</param>
internal sealed record ApolloPathSelectionNode(
    ApolloMappingLocation Location,
    ApolloPathSelectionKind Kind,
    ApolloPathNode Path)
    : ApolloMappingNode(Location), IApolloSelectionNode
{
    /// <summary>
    /// Gets the output name for a <see cref="ApolloPathSelectionKind.Field"/> item,
    /// otherwise <c>null</c>.
    /// </summary>
    public string? Name
        => Kind is ApolloPathSelectionKind.Field ? ((ApolloKeyNode)Path.Head).Name : null;
}
