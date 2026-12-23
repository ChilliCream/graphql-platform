namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A node that can start a path: a variable, <c>@</c>, a key, <c>$( )</c> or a literal.
/// </summary>
internal interface IApolloPathHeadNode
{
    /// <summary>
    /// Gets the location of the node in the mapping text.
    /// </summary>
    ApolloMappingLocation Location { get; }
}
