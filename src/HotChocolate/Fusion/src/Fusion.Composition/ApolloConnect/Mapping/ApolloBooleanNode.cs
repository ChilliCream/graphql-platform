namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A <c>true</c> or <c>false</c> literal.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Value">The boolean value.</param>
internal sealed record ApolloBooleanNode(ApolloMappingLocation Location, bool Value)
    : ApolloMappingNode(Location), IApolloExpressionNode, IApolloPathHeadNode;
