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
        ImmutableArray<string> scalarNames)
    {
        Types = types;
        ScalarNames = scalarNames;
        _typesByName = types.ToImmutableDictionary(t => t.Name, StringComparer.Ordinal);
    }

    /// <summary>
    /// Gets the input object types of the router context, starting with <c>RouterContext</c>.
    /// </summary>
    public ImmutableArray<RouterContextType> Types { get; }

    /// <summary>
    /// Gets the names of the scalar types the built-in default declares.
    /// </summary>
    public ImmutableArray<string> ScalarNames { get; }

    /// <summary>
    /// Gets the <c>RouterContext</c> root type.
    /// </summary>
    public RouterContextType Root => _typesByName[WellKnownTypeNames.RouterContext];

    public bool TryGetType(string name, [NotNullWhen(true)] out RouterContextType? type)
        => _typesByName.TryGetValue(name, out type);
}
