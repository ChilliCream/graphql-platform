namespace HotChocolate.Fusion.RouterContext;

/// <summary>
/// The kind of owner of a router context field.
/// </summary>
internal enum RouterContextOwnerKind
{
    /// <summary>
    /// The built-in default.
    /// </summary>
    BuiltIn,

    /// <summary>
    /// The definitions of the gateway owner.
    /// </summary>
    Gateway,

    /// <summary>
    /// A source schema.
    /// </summary>
    SourceSchema
}
