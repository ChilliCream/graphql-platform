using System.Collections.Immutable;

namespace HotChocolate.Fusion.ApolloConnect.Mapping;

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
