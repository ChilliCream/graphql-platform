namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A parsed Apollo mapping. Exactly one of <see cref="Value"/> and <see cref="Selection"/>
/// is set.
/// </summary>
/// <param name="Location">The location of the whole mapping text.</param>
/// <param name="Version">The connect version whose mapping language was parsed.</param>
/// <param name="Value">
/// The expression when the mapping produces a value, otherwise <c>null</c>.
/// </param>
/// <param name="Selection">
/// The selection list when the mapping is a list of named items, otherwise <c>null</c>.
/// </param>
internal sealed record ApolloMappingDocumentNode(
    ApolloMappingLocation Location,
    ConnectVersion Version,
    IApolloExpressionNode? Value,
    ApolloSelectionListNode? Selection)
    : ApolloMappingNode(Location);
