using System.Collections.Immutable;

namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// An array literal.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Items">The elements of the array.</param>
internal sealed record ApolloArrayNode(
    ApolloMappingLocation Location,
    ImmutableArray<IApolloExpressionNode> Items)
    : ApolloMappingNode(Location), IApolloExpressionNode, IApolloPathHeadNode;
