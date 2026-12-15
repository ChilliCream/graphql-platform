namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// An object literal, written as a braced selection list.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Selection">The items of the object.</param>
internal sealed record ApolloObjectNode(
    ApolloMappingLocation Location,
    ApolloSelectionListNode Selection)
    : ApolloMappingNode(Location), IApolloExpressionNode, IApolloPathHeadNode;
