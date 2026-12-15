using System.Collections.Immutable;

namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A list of selection items, either the whole mapping or the body of braces.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Items">The items, in order.</param>
internal sealed record ApolloSelectionListNode(
    ApolloMappingLocation Location,
    ImmutableArray<IApolloSelectionNode> Items)
    : ApolloMappingNode(Location);
