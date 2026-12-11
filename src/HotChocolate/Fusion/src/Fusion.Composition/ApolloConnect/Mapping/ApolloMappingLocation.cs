namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// The location of an Apollo mapping node in the mapping text.
/// </summary>
/// <param name="Start">The offset of the first character of the node.</param>
/// <param name="End">The offset after the last character of the node.</param>
/// <param name="Line">The 1-based line on which the node starts.</param>
/// <param name="Column">The 1-based column at which the node starts.</param>
internal sealed record ApolloMappingLocation(int Start, int End, int Line, int Column);
