namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// The <c>errors</c> argument of a <c>@source</c> or <c>@connect</c> application.
/// </summary>
/// <param name="Message">
/// The mapping that selects the error message, or <c>null</c> when the field is not set.
/// </param>
/// <param name="Extensions">
/// The mapping that selects the error extensions, or <c>null</c> when the field is not set.
/// </param>
internal sealed record ConnectErrors(string? Message, string? Extensions);
