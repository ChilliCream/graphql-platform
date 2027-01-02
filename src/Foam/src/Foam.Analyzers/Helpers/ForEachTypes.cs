using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Helpers;

internal static class ForEachTypes
{
    public const string Unit = "global::Foam.Unit";
    public const string ArrayPrefix = "global::System.Collections.Immutable.ImmutableArray<";
    public const string ItemSuffix = ".item";
    public const string MissingItem = "unresolved ForEach item";
    public const string DynamicItem = "dynamic ForEach item";

    /// <summary>The authored limit of a ParallelForEach call, or null if it has none.</summary>
    public static ExpressionSyntax? FindLimit(InvocationExpressionSyntax loop)
        => loop.ArgumentList.Arguments.Count == 3
            ? SymbolExtensions.ArgumentFor(loop.ArgumentList.Arguments, 2, "maxDegreeOfParallelism")
            : null;

    public static string Enumerable(string item) => $"global::System.Collections.Generic.IEnumerable<{item}>";

    public static string? Result(string? body, bool collect)
        => body is null ? null
        : !collect && body == Unit ? Unit : $"{ArrayPrefix}{body}>";

    public static int ReadCollectionIterationDepth(Compilation compilation, ITypeSymbol? type)
    {
        var depth = 0;
        HashSet<ITypeSymbol>? visited = null;
        while (type is IArrayTypeSymbol || type is INamedTypeSymbol named && IsFrameworkEnumerable(named))
        {
            if (!(visited ??= [with(SymbolEqualityComparer.Default)]).Add(type))
            {
                break;
            }
            depth++;
            type = type is IArrayTypeSymbol array ? array.ElementType : ElementType(compilation, type);
        }
        return depth;
    }

    private static bool IsFrameworkEnumerable(INamedTypeSymbol type)
    {
        if (!IsFrameworkAssembly(type.ContainingAssembly?.Identity))
        {
            return false;
        }

        var ns = type.ContainingNamespace.ToDisplayString();
        return (ns == "System.Collections" || ns.StartsWith("System.Collections.", StringComparison.Ordinal))
            && (
                type.SpecialType == SpecialType.System_Collections_IEnumerable
                || type.AllInterfaces.Any(static item =>
                    item.SpecialType == SpecialType.System_Collections_IEnumerable
                ));
    }

    private static bool IsFrameworkCollection(FlowTypeInfo? type)
        => type is { IsArray: true }
        || type is not null
            && IsFrameworkAssembly(type.Assembly)
            && type.Name.StartsWith("global::System.Collections.", StringComparison.Ordinal);

    private static bool IsFrameworkAssembly(AssemblyIdentity? identity)
        => identity is { IsStrongName: true, Name: var assembly }
        && (
            assembly is "System.Private.CoreLib" or "System.Runtime" or "System.ObjectModel" or "System.Collections"
            || assembly.StartsWith("System.Collections.", StringComparison.Ordinal));

    public static bool KeepsCollectedItems(string? source, FlowTypeInfo? target)
        => source?.StartsWith(ArrayPrefix, StringComparison.Ordinal) == true
        && target is { Arguments.Count: 1 }
        && IsFrameworkCollection(target)
        && (
            source == target.DisplayName
            || (
                target.IsInvariantArrayInterface
                || target.Name
                    is "global::System.Collections.Generic.IEnumerable<T>"
                        or "global::System.Collections.Generic.IReadOnlyCollection<T>"
                        or "global::System.Collections.Generic.IReadOnlyList<T>")
                && source == Result(target.Arguments[0].DisplayName, collect: true));

    public static ITypeSymbol? CollectionElementType(Compilation compilation, ICollectionExpressionOperation collection)
    {
        if (collection.Type is IArrayTypeSymbol array)
        {
            return array.ElementType;
        }

        if (collection.ConstructMethod is { IsStatic: true } builder
            && builder.Parameters.LastOrDefault()?.Type is INamedTypeSymbol { TypeArguments.Length: 1 } span)
        {
            // C# requires a ReadOnlySpan<T> as the builder method's last parameter.
            return span.TypeArguments[0];
        }

        if (collection.Type is not INamedTypeSymbol { TypeArguments.Length: 1 } type)
        {
            return null;
        }

        var standard = type.Name switch
        {
            "List" => "System.Collections.Generic.List`1",
            "HashSet" => "System.Collections.Generic.HashSet`1",
            "Span" => "System.Span`1",
            "ReadOnlySpan" => "System.ReadOnlySpan`1",
            _ => null
        };
        return
            type.OriginalDefinition.SpecialType
                is SpecialType.System_Collections_Generic_IEnumerable_T
                    or SpecialType.System_Collections_Generic_ICollection_T
                    or SpecialType.System_Collections_Generic_IList_T
                    or SpecialType.System_Collections_Generic_IReadOnlyCollection_T
                    or SpecialType.System_Collections_Generic_IReadOnlyList_T
            || standard is not null
                && SymbolEqualityComparer.Default.Equals(
                    type.OriginalDefinition,
                    compilation.GetTypeByMetadataName(standard))
            ? type.TypeArguments[0]
            : null;
    }

    public static ITypeSymbol? ElementType(Compilation compilation, ITypeSymbol? source)
    {
        if (source is null or { TypeKind: TypeKind.Error or TypeKind.Dynamic })
        {
            return null;
        }

        var enumerable = compilation.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T);
        if (source is INamedTypeSymbol named
            && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, enumerable))
        {
            return named.TypeArguments[0];
        }

        ITypeSymbol? item = null;
        foreach (var candidate in source.AllInterfaces)
        {
            if (!SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, enumerable))
            {
                continue;
            }

            if (item is not null)
            {
                return null;
            }

            item = candidate.TypeArguments[0];
        }

        return item;
    }
}
