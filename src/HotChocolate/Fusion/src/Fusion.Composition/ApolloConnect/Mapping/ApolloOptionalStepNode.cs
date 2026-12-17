namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// The postfix <c>?</c> step.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
internal sealed record ApolloOptionalStepNode(ApolloMappingLocation Location)
    : ApolloMappingNode(Location), IApolloPathStepNode;
