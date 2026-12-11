namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// An application of the <c>@source</c> directive. A property is <c>null</c> when the argument
/// is not set.
/// </summary>
/// <param name="Name">
/// The name of the source.
/// </param>
/// <param name="Http">
/// The <c>http</c> argument.
/// </param>
/// <param name="Errors">
/// The <c>errors</c> argument.
/// </param>
/// <param name="IsSuccess">
/// The mapping of the <c>isSuccess</c> argument.
/// </param>
internal sealed record SourceApplication(
    string? Name,
    SourceHttp? Http,
    ConnectErrors? Errors,
    string? IsSuccess);
