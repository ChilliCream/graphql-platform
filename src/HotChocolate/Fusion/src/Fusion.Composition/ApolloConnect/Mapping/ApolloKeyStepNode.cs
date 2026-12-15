namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A key lookup step <c>.key</c>.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Key">The key to look up.</param>
internal sealed record ApolloKeyStepNode(ApolloMappingLocation Location, ApolloKeyNode Key)
    : ApolloMappingNode(Location), IApolloPathStepNode;
