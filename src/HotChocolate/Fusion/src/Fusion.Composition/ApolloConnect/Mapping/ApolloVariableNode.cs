namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// The input <c>$</c> or a named variable such as <c>$args</c>.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Name">The name after <c>$</c>, or <c>null</c> for the input <c>$</c>.</param>
internal sealed record ApolloVariableNode(ApolloMappingLocation Location, string? Name)
    : ApolloMappingNode(Location), IApolloPathHeadNode;
