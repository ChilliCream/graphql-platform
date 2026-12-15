namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A string literal.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Value">The decoded string value.</param>
internal sealed record ApolloStringNode(ApolloMappingLocation Location, string Value)
    : ApolloMappingNode(Location), IApolloExpressionNode, IApolloPathHeadNode;
