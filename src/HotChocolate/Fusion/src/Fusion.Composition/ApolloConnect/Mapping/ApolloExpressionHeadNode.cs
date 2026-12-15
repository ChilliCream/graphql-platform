namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// An expression wrapped in <c>$( )</c> that starts a path.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Expression">The wrapped expression.</param>
internal sealed record ApolloExpressionHeadNode(
    ApolloMappingLocation Location,
    IApolloExpressionNode Expression)
    : ApolloMappingNode(Location), IApolloPathHeadNode;
