namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A node of a parsed Apollo mapping.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
internal abstract record ApolloMappingNode(ApolloMappingLocation Location);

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
