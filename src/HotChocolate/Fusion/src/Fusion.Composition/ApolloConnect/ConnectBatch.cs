namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// The <c>batch</c> argument of a <c>@connect</c> application.
/// </summary>
/// <param name="MaxSize">
/// The maximum batch size, or <c>null</c> when the field is not set.
/// </param>
internal sealed record ConnectBatch(int? MaxSize);
