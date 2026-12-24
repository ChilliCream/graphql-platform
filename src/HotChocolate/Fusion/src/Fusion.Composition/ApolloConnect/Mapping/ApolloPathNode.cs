using System.Collections.Immutable;

namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A path: a head followed by steps and an optional terminal selection list.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Head">The node the path starts at.</param>
/// <param name="Steps">The steps applied to the head, in order.</param>
/// <param name="Selection">
/// The selection list applied to the result of the steps, or <c>null</c> when the path has none.
/// </param>
internal sealed record ApolloPathNode(
    ApolloMappingLocation Location,
    IApolloPathHeadNode Head,
    ImmutableArray<IApolloPathStepNode> Steps,
    ApolloSelectionListNode? Selection)
    : ApolloMappingNode(Location), IApolloExpressionNode
{
    /// <summary>
    /// Gets a value indicating whether the path is a single key, optionally followed by
    /// <c>?</c> and a selection list.
    /// </summary>
    public bool IsSingleKey
        => Head is ApolloKeyNode
            && (Steps.Length == 0 || (Steps.Length == 1 && Steps[0] is ApolloOptionalStepNode));
}
