namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// The <c>http</c> argument of a <c>@source</c> application. A property is <c>null</c> when
/// the field is not set.
/// </summary>
/// <param name="BaseUrl">
/// The base URL of the source.
/// </param>
/// <param name="Headers">
/// The header mappings of the source.
/// </param>
/// <param name="Path">
/// The mapping that selects the path.
/// </param>
/// <param name="QueryParams">
/// The mapping that selects the query parameters.
/// </param>
internal sealed record SourceHttp(
    string? BaseUrl,
    IReadOnlyList<ConnectHeader> Headers,
    string? Path,
    string? QueryParams);
