namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A number literal.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Value">
/// The number in canonical form: no leading zeros in the integer part, <c>0</c> for an
/// omitted integer part and for an empty fraction.
/// </param>
internal sealed record ApolloNumberNode(ApolloMappingLocation Location, string Value)
    : ApolloMappingNode(Location), IApolloExpressionNode, IApolloPathHeadNode;
