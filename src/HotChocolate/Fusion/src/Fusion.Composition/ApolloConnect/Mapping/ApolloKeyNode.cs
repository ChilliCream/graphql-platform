namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A key: a field of the input when it starts a path, otherwise a property name or alias.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Name">The decoded key.</param>
/// <param name="IsQuoted">A value indicating whether the key was written as a string.</param>
internal sealed record ApolloKeyNode(ApolloMappingLocation Location, string Name, bool IsQuoted)
    : ApolloMappingNode(Location), IApolloPathHeadNode;
