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

/// <summary>
/// The input <c>$</c> or a named variable such as <c>$args</c>.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Name">The name after <c>$</c>, or <c>null</c> for the input <c>$</c>.</param>
internal sealed record ApolloVariableNode(ApolloMappingLocation Location, string? Name)
    : ApolloMappingNode(Location), IApolloPathHeadNode;

/// <summary>
/// The current value <c>@</c>.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
internal sealed record ApolloCurrentValueNode(ApolloMappingLocation Location)
    : ApolloMappingNode(Location), IApolloPathHeadNode;

/// <summary>
/// A key: a field of the input when it starts a path, otherwise a property name or alias.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Name">The decoded key.</param>
/// <param name="IsQuoted">A value indicating whether the key was written as a string.</param>
internal sealed record ApolloKeyNode(ApolloMappingLocation Location, string Name, bool IsQuoted)
    : ApolloMappingNode(Location), IApolloPathHeadNode;

/// <summary>
/// An expression wrapped in <c>$( )</c> that starts a path.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Expression">The wrapped expression.</param>
internal sealed record ApolloExpressionHeadNode(
    ApolloMappingLocation Location,
    IApolloExpressionNode Expression)
    : ApolloMappingNode(Location), IApolloPathHeadNode;

/// <summary>
/// A key lookup step <c>.key</c>.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Key">The key to look up.</param>
internal sealed record ApolloKeyStepNode(ApolloMappingLocation Location, ApolloKeyNode Key)
    : ApolloMappingNode(Location), IApolloPathStepNode;

/// <summary>
/// A method call step <c>-&gt;name(args)</c>.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Name">The method name.</param>
/// <param name="Arguments">
/// The arguments, or <c>null</c> when the call has no parentheses.
/// </param>
internal sealed record ApolloMethodStepNode(
    ApolloMappingLocation Location,
    string Name,
    ImmutableArray<IApolloExpressionNode>? Arguments)
    : ApolloMappingNode(Location), IApolloPathStepNode;

/// <summary>
/// The postfix <c>?</c> step.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
internal sealed record ApolloOptionalStepNode(ApolloMappingLocation Location)
    : ApolloMappingNode(Location), IApolloPathStepNode;
