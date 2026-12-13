namespace HotChocolate.Fusion.RouterContext;

/// <summary>
/// The source a router context field takes its value from.
/// </summary>
internal enum RouterContextBindingKind
{
    /// <summary>
    /// A value of the settings, bound by <c>@fromSettings</c>.
    /// </summary>
    Settings,

    /// <summary>
    /// An environment variable, bound by <c>@fromEnvironmentVariable</c>.
    /// </summary>
    EnvironmentVariable,

    /// <summary>
    /// Another value of the router context, bound by <c>@fromRouterContext</c>.
    /// </summary>
    RouterContext,

    /// <summary>
    /// The incoming HTTP request, bound by <c>@fromHttpContext</c>.
    /// </summary>
    HttpContext
}
