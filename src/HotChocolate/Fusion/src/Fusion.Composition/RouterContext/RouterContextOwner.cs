namespace HotChocolate.Fusion.RouterContext;

/// <summary>
/// Identifies who declares a router context field.
/// </summary>
internal readonly record struct RouterContextOwner
{
    private RouterContextOwner(RouterContextOwnerKind kind, string name)
    {
        Kind = kind;
        Name = name;
    }

    /// <summary>
    /// Gets the kind of the owner.
    /// </summary>
    public RouterContextOwnerKind Kind { get; }

    /// <summary>
    /// Gets the name used to refer to the owner in messages: <c>built-in</c>, <c>gateway</c> or
    /// the name of the source schema.
    /// </summary>
    public string Name { get; }

    public static RouterContextOwner BuiltIn { get; } = new(RouterContextOwnerKind.BuiltIn, "built-in");

    public static RouterContextOwner Gateway { get; } = new(RouterContextOwnerKind.Gateway, "gateway");

    public static RouterContextOwner SourceSchema(string name)
        => new(RouterContextOwnerKind.SourceSchema, name);
}
