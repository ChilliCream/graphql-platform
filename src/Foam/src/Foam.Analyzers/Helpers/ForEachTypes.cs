using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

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
