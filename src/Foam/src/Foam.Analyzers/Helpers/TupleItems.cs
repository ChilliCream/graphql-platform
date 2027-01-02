using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Helpers;

internal static class TupleItems
{
    public static readonly string[] BranchNames =
    [
        "first",
        "second",
        "third",
        "fourth",
        "fifth",
        "sixth",
        "seventh",
        "eighth"
    ];

    public static string? Format(string?[] types)
        => types.All(static type => type is not null) ? $"({string.Join(", ", types)})" : null;

    public static string[]? Types(string type, int count)
        => SyntaxFactory.ParseTypeName(type) is TupleTypeSyntax tuple && tuple.Elements.Count == count
            ? tuple.Elements.Select(static element => element.Type.ToString()).ToArray()
            : null;
}
