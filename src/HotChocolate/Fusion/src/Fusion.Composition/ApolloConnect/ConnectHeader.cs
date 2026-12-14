namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// A header mapping of an <c>http</c> argument.
/// </summary>
/// <param name="Name">
/// The name of the header.
/// </param>
/// <param name="From">
/// The name of the incoming header to propagate, or <c>null</c> when the argument is not set.
/// </param>
/// <param name="Value">
/// The header value, or <c>null</c> when the argument is not set. A list of values is joined
/// with <c>", "</c>.
/// </param>
internal sealed record ConnectHeader(string? Name, string? From, string? Value);
