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

/// <summary>
/// An item made of a path without an alias.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Kind">How the result of the path is placed in the output.</param>
/// <param name="Path">The path.</param>
internal sealed record ApolloPathSelectionNode(
    ApolloMappingLocation Location,
    ApolloPathSelectionKind Kind,
    ApolloPathNode Path)
    : ApolloMappingNode(Location), IApolloSelectionNode
{
    /// <summary>
    /// Gets the output name for a <see cref="ApolloPathSelectionKind.Field"/> item,
    /// otherwise <c>null</c>.
    /// </summary>
    public string? Name
        => Kind is ApolloPathSelectionKind.Field ? ((ApolloKeyNode)Path.Head).Name : null;
}

/// <summary>
/// How the result of an unaliased path item is placed in the output.
/// </summary>
internal enum ApolloPathSelectionKind
{
    /// <summary>
    /// A single key path, whose result is written under the key.
    /// </summary>
    Field,

    /// <summary>
    /// A path after <c>...</c>, whose object result is merged into the output.
    /// </summary>
    Spread,

    /// <summary>
    /// A path that is not a single key and ends in a selection list, whose object result is
    /// merged into the output.
    /// </summary>
    ImplicitSpread,

    /// <summary>
    /// A path that is not a single key and has no selection list, whose result is the output.
    /// It must be the only item of its list.
    /// </summary>
    Anonymous
}
