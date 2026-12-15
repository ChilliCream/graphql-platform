namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A step of a path: a key lookup, a method call or the postfix <c>?</c>.
/// </summary>
internal interface IApolloPathStepNode
{
    /// <summary>
    /// Gets the location of the node in the mapping text.
    /// </summary>
    ApolloMappingLocation Location { get; }
}
