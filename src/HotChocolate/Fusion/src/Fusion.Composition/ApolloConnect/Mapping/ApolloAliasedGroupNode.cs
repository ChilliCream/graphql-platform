namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// An item <c>alias: { ... }</c> that applies a selection list to the current input.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Alias">The output name.</param>
/// <param name="Selection">The selection list.</param>
internal sealed record ApolloAliasedGroupNode(
    ApolloMappingLocation Location,
    ApolloKeyNode Alias,
    ApolloSelectionListNode Selection)
    : ApolloMappingNode(Location), IApolloSelectionNode;
