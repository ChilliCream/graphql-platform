using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace HotChocolate.Fusion.RouterContext;

/// <summary>
/// The router context of a composed gateway, merged from the built-in default, the definitions of
/// the gateway owner and the contributions of the source schemas.
/// </summary>
internal sealed class RouterContextDefinition
{
    private readonly ImmutableDictionary<string, RouterContextType> _typesByName;

    public RouterContextDefinition(
        ImmutableArray<RouterContextType> types,
        ImmutableArray<string> scalarNames,
        bool isUsed)
    {
        Types = types;
        ScalarNames = scalarNames;
        IsUsed = isUsed;
        _typesByName = types.ToImmutableDictionary(t => t.Name, StringComparer.Ordinal);
    }

    /// <summary>
    /// Gets the input object types of the router context, starting with the root.
    /// </summary>
    public ImmutableArray<RouterContextType> Types { get; }

    /// <summary>
    /// Gets the names of the scalar types the built-in default declares.
    /// </summary>
    public ImmutableArray<string> ScalarNames { get; }

    /// <summary>
    /// Gets a value indicating whether the router context is part of the execution schema. It is
    /// when a field beyond the built-in default exists or a connector mapping references
    /// <c>$context</c>.
    /// </summary>
    public bool IsUsed { get; }

    /// <summary>
    /// Gets the composed root type.
    /// </summary>
    public RouterContextType Root => Types[0];

    /// <summary>
    /// Gets the root fields the Apollo connect translation generated for the mappings it emits.
    /// </summary>
    public IReadOnlySet<RouterContextField> GeneratedFields { get; init; } =
        ImmutableHashSet<RouterContextField>.Empty;

    public bool TryGetType(string name, [NotNullWhen(true)] out RouterContextType? type)
        => _typesByName.TryGetValue(name, out type);
}
