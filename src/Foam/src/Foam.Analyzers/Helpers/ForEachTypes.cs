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
