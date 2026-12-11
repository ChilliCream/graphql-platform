namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// The <c>http</c> argument of a <c>@connect</c> application. A property is <c>null</c> when
/// the field is not set.
/// </summary>
/// <param name="Method">
/// The HTTP method of the one method field that is set.
/// </param>
/// <param name="Url">
/// The URL template of the method field.
/// </param>
/// <param name="Body">
/// The mapping that selects the request body.
/// </param>
/// <param name="Headers">
/// The header mappings of the connector.
/// </param>
/// <param name="Path">
/// The mapping that selects the path.
/// </param>
/// <param name="QueryParams">
/// The mapping that selects the query parameters.
/// </param>
internal sealed record ConnectHttp(
    ConnectHttpMethod Method,
    string Url,
    string? Body,
    IReadOnlyList<ConnectHeader> Headers,
    string? Path,
    string? QueryParams);
