using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Names types in a separate generated file, using one canonical spelling per reference.
/// </summary>
internal sealed class GeneratedTypeNames(Compilation compilation)
{
    private static readonly ConditionalWeakTable<Compilation, GeneratedTypeNames> s_cache = new();
    private readonly bool _hasAliasOnlyReferences = compilation.ExternalReferences.Any(static reference =>
        !reference.Properties.Aliases.IsDefaultOrEmpty && !reference.Properties.Aliases.Contains("global")
    );
    public bool HasReferenceAliases => _hasAliasOnlyReferences;

    private readonly ConcurrentDictionary<IAssemblySymbol, string?> _aliases = new(SymbolEqualityComparer.Default);

    public string? Write(
        ITypeSymbol type,
        out ITypeSymbol? unavailable,
        out Dictionary<IAssemblySymbol, string>? aliases,
        bool runtime = false)
    {
        aliases = null;
        unavailable = FindUnavailable(type, ref aliases);
        if (unavailable is not null)
        {
            return null;
        }

        return aliases is null
            ? runtime
                ? type.RuntimeTypeName()
                : type.TypeName()
            : WriteAliased(type, aliases, runtime);
    }

    public string? WriteAlias(ITypeSymbol type, out ITypeSymbol? unavailable)
    {
        Dictionary<IAssemblySymbol, string>? aliases = null;
        unavailable = FindUnavailable(type, ref aliases);
        return unavailable is null && aliases is not null ? WriteAliased(type, aliases, runtime: false) : null;
    }

    /// <summary>
    /// Writes a type without the nullability of its reference types, or returns null when generated code cannot name it.
    /// </summary>
    public string? WriteOblivious(ITypeSymbol type, out Dictionary<IAssemblySymbol, string>? aliases)
    {
        aliases = null;
        if (FindUnavailable(type, ref aliases) is not null)
        {
            return null;
        }

        return aliases is null
            ? type.ToDisplayString(SymbolExtensions.s_obliviousTypeFormat)
            : WriteAliased(type.ToDisplayParts(SymbolExtensions.s_obliviousTypeFormat), aliases, runtime: false);
    }

    public ITypeSymbol? FindUnavailable(ITypeSymbol type)
    {
        Dictionary<IAssemblySymbol, string>? aliases = null;
        return FindUnavailable(type, ref aliases);
    }

    private ITypeSymbol? FindUnavailable(ITypeSymbol type, ref Dictionary<IAssemblySymbol, string>? aliases)
    {
        if (type is IArrayTypeSymbol array)
        {
            return FindUnavailable(array.ElementType, ref aliases);
        }
        if (type is IPointerTypeSymbol pointer)
        {
            return FindUnavailable(pointer.PointedAtType, ref aliases);
        }
        if (type is IFunctionPointerTypeSymbol pointerType)
        {
            var signature = pointerType.Signature;
            if (FindUnavailable(signature.ReturnType, ref aliases) is { } item)
            {
                return item;
            }
            foreach (var parameter in signature.Parameters)
            {
                if (FindUnavailable(parameter.Type, ref aliases) is { } unavailable)
                {
                    return unavailable;
                }
            }
            return null;
        }
        if (type is not INamedTypeSymbol named || named.TypeKind == TypeKind.Error)
        {
            return null;
        }
        if (named.IsFileLocal || named.IsAnonymousType)
        {
            return named;
        }
        if (_hasAliasOnlyReferences
            && named.SpecialType == SpecialType.None
            && named.ContainingType is null
            && named.ContainingAssembly is { } assembly
            && !SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly)
            && (aliases is null || !aliases.ContainsKey(assembly)))
        {
            if (AliasFor(assembly) is { } alias)
            {
                (aliases ??= [with(SymbolEqualityComparer.Default)]).Add(assembly, alias);
            }
        }
        if (named.ContainingType is { } containing
            && FindUnavailable(containing, ref aliases) is { } parent)
        {
            return parent;
        }
        foreach (var argument in named.TypeArguments)
        {
            if (FindUnavailable(argument, ref aliases) is { } unavailable)
            {
                return unavailable;
            }
        }
        return null;
    }

    /// <summary>
    /// Whether the project can name the assembly with this extern alias.
    /// </summary>
    public bool HasAlias(IAssemblySymbol assembly, string alias)
        => AliasFor(assembly) == alias
        || compilation.GetMetadataReference(assembly)?.Properties.Aliases.Contains(alias) == true;

    public string? AliasFor(IAssemblySymbol assembly)
    {
        if (!_aliases.TryGetValue(assembly, out var alias))
        {
            var candidates = new SortedSet<string>(StringComparer.Ordinal);
            var shared = new HashSet<string>(StringComparer.Ordinal);
            Guid? manifestId = null;
            foreach (var reference in compilation.ExternalReferences)
            {
                var symbol = compilation.GetAssemblyOrModuleSymbol(reference);
                var sameAssembly = SymbolEqualityComparer.Default.Equals(symbol, assembly);
                if (!sameAssembly
                    && symbol is null
                    && reference is PortableExecutableReference duplicate)
                {
                    // Roslyn exposes only one assembly symbol for duplicate PE images.
                    manifestId ??= compilation.GetMetadataReference(assembly) is PortableExecutableReference primary
                        ? ReadManifestId(primary)
                        : Guid.Empty;
                    sameAssembly = manifestId != Guid.Empty && manifestId == ReadManifestId(duplicate);
                }

                var referenceAliases = reference.Properties.Aliases;
                if (sameAssembly)
                {
                    if (referenceAliases.IsDefaultOrEmpty)
                    {
                        candidates.Add("global");
                    }
                    else
                    {
                        candidates.UnionWith(referenceAliases);
                    }
                }
                else if (!referenceAliases.IsDefaultOrEmpty)
                {
                    shared.UnionWith(referenceAliases);
                }
            }
            if (!candidates.Contains("global"))
            {
                // A shared alias still names distinct namespaces when the reference offers no other spelling.
                alias =
                    candidates.FirstOrDefault(candidate => !shared.Contains(candidate)) ?? candidates.FirstOrDefault();
            }
            _aliases.TryAdd(assembly, alias);
        }
        return alias;
    }

    internal static Guid ReadManifestId(PortableExecutableReference reference)
    {
        try
        {
            return
                reference.GetMetadata() is AssemblyMetadata assembly && assembly.GetModules() is { Length: > 0 } modules
                ? modules[0].GetModuleVersionId()
                : Guid.Empty;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A reference can provide its own metadata reader. No failure here proves a duplicate.
            return Guid.Empty;
        }
    }

    public string Format(ITypeSymbol type, bool runtime = false)
    {
        Dictionary<IAssemblySymbol, string>? aliases = null;
        if (_hasAliasOnlyReferences)
        {
            FindUnavailable(type, ref aliases);
        }
        return aliases is null
            ? runtime
                ? type.RuntimeTypeName()
                : type.TypeName()
            : WriteAliased(type, aliases, runtime);
    }

    private static string WriteAliased(ITypeSymbol type, Dictionary<IAssemblySymbol, string> aliases, bool runtime)
        => WriteAliased(
            type.ToDisplayParts(runtime ? SymbolExtensions.s_runtimeTypeFormat : SymbolExtensions.s_typeFormat),
            aliases,
            runtime);

    private static string WriteAliased(
        ImmutableArray<SymbolDisplayPart> parts,
        Dictionary<IAssemblySymbol, string> aliases,
        bool runtime)
    {
        var name = new StringBuilder();
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Kind == SymbolDisplayPartKind.Keyword && part.ToString() == "global")
            {
                var j = i + 2; // The token following global is ::.
                while (j < parts.Length && parts[j].Kind == SymbolDisplayPartKind.NamespaceName)
                {
                    j += 2;
                }
                if (j < parts.Length
                    && parts[j].Symbol is INamedTypeSymbol { ContainingAssembly: { } assembly }
                    && aliases.TryGetValue(assembly, out var alias))
                {
                    name.Append(CSharpIdentifier.Escape(alias));
                    continue;
                }
            }
            name.Append(runtime && part.Symbol is IDynamicTypeSymbol ? "global::System.Object" : part.ToString());
        }
        return name.ToString();
    }

    public static GeneratedTypeNames For(Compilation compilation)
        => s_cache.GetValue(compilation, static source => new(source));
}
