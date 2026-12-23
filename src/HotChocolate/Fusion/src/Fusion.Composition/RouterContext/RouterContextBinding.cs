namespace HotChocolate.Fusion.RouterContext;

/// <summary>
/// The binding of a router context field to the source of its value.
/// </summary>
internal sealed class RouterContextBinding
{
    private RouterContextBinding(
        RouterContextBindingKind kind,
        string? value,
        string? settingsSourceSchemaName)
    {
        Kind = kind;
        Value = value;
        SettingsSourceSchemaName = settingsSourceSchemaName;
    }

    /// <summary>
    /// Gets the kind of source the field is bound to.
    /// </summary>
    public RouterContextBindingKind Kind { get; }

    /// <summary>
    /// Gets the settings path, environment variable name or router context path of the binding,
    /// or <c>null</c> for an HTTP context binding.
    /// </summary>
    public string? Value { get; }

    /// <summary>
    /// Gets the name of the source schema whose settings a settings path is relative to, or
    /// <c>null</c> when the path starts at the gateway settings root.
    /// </summary>
    public string? SettingsSourceSchemaName { get; }

    public static RouterContextBinding FromSettings(string path, string? sourceSchemaName)
        => new(RouterContextBindingKind.Settings, path, sourceSchemaName);

    public static RouterContextBinding FromEnvironmentVariable(string name)
        => new(RouterContextBindingKind.EnvironmentVariable, name, null);

    public static RouterContextBinding FromRouterContext(string path)
        => new(RouterContextBindingKind.RouterContext, path, null);

    public static RouterContextBinding FromHttpContext()
        => new(RouterContextBindingKind.HttpContext, null, null);
}
