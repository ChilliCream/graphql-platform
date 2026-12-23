namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// How the result of an unaliased path item is placed in the output.
/// </summary>
internal enum ApolloPathSelectionKind
{
    /// <summary>
    /// A single key path, whose result is written under the key.
    /// </summary>
    Field,

    /// <summary>
    /// A path after <c>...</c>, whose object result is merged into the output.
    /// </summary>
    Spread,

    /// <summary>
    /// A path that is not a single key and ends in a selection list, whose object result is
    /// merged into the output.
    /// </summary>
    ImplicitSpread,

    /// <summary>
    /// A path that is not a single key and has no selection list, whose result is the output.
    /// It must be the only item of its list.
    /// </summary>
    Anonymous
}
