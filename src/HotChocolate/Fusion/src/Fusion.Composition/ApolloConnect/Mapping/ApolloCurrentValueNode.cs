namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// The current value <c>@</c>.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
internal sealed record ApolloCurrentValueNode(ApolloMappingLocation Location)
    : ApolloMappingNode(Location), IApolloPathHeadNode;
