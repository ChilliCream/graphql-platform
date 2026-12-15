namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A node of a parsed Apollo mapping.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
internal abstract record ApolloMappingNode(ApolloMappingLocation Location);
