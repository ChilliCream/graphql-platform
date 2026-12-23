using System.Collections.Immutable;

namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A chain of two or more operands joined by the same binary operator.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Operator">The operator that joins the operands.</param>
/// <param name="Operands">The operands, in order.</param>
internal sealed record ApolloOperatorNode(
    ApolloMappingLocation Location,
    ApolloOperator Operator,
    ImmutableArray<IApolloExpressionNode> Operands)
    : ApolloMappingNode(Location), IApolloExpressionNode;
