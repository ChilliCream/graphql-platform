namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// An item of a selection list.
/// </summary>
internal interface IApolloSelectionNode
{
    /// <summary>
    /// Gets the location of the node in the mapping text.
    /// </summary>
    ApolloMappingLocation Location { get; }
}
