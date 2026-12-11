using System.Collections.Immutable;

namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A string literal.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Value">The decoded string value.</param>
internal sealed record ApolloStringNode(ApolloMappingLocation Location, string Value)
    : ApolloMappingNode(Location), IApolloExpressionNode, IApolloPathHeadNode;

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

/// <summary>
/// A <c>true</c> or <c>false</c> literal.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Value">The boolean value.</param>
internal sealed record ApolloBooleanNode(ApolloMappingLocation Location, bool Value)
    : ApolloMappingNode(Location), IApolloExpressionNode, IApolloPathHeadNode;

/// <summary>
/// The <c>null</c> literal.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
internal sealed record ApolloNullNode(ApolloMappingLocation Location)
    : ApolloMappingNode(Location), IApolloExpressionNode, IApolloPathHeadNode;

/// <summary>
/// An object literal, written as a braced selection list.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Selection">The items of the object.</param>
internal sealed record ApolloObjectNode(
    ApolloMappingLocation Location,
    ApolloSelectionListNode Selection)
    : ApolloMappingNode(Location), IApolloExpressionNode, IApolloPathHeadNode;

/// <summary>
/// An array literal.
/// </summary>
/// <param name="Location">The location of the node in the mapping text.</param>
/// <param name="Items">The elements of the array.</param>
internal sealed record ApolloArrayNode(
    ApolloMappingLocation Location,
    ImmutableArray<IApolloExpressionNode> Items)
    : ApolloMappingNode(Location), IApolloExpressionNode, IApolloPathHeadNode;
