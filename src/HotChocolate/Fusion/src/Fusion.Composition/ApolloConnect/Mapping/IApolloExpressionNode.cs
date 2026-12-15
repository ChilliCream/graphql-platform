namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A node that produces a value: a literal, a path or an operator chain.
/// </summary>
internal interface IApolloExpressionNode
{
    /// <summary>
    /// Gets the location of the node in the mapping text.
    /// </summary>
    ApolloMappingLocation Location { get; }
}
