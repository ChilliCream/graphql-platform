namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// An item <c>alias: expression</c>.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Alias">The output name.</param>
/// <param name="Value">The expression that produces the value.</param>
internal sealed record ApolloAliasedValueNode(
    ApolloMappingLocation Location,
    ApolloKeyNode Alias,
    IApolloExpressionNode Value)
    : ApolloMappingNode(Location), IApolloSelectionNode;
