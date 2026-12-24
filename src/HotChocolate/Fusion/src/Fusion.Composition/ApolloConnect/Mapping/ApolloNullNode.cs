namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// The <c>null</c> literal.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
internal sealed record ApolloNullNode(ApolloMappingLocation Location)
    : ApolloMappingNode(Location), IApolloExpressionNode, IApolloPathHeadNode;
