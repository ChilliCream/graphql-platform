using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Helpers;

internal static class GeneratedAliasMap
{
    public static void Collect(string? type, ref SortedSet<string>? aliases)
    {
        if (type is null)
        {
            return;
        }

        var index = 0;
        while ((index = type.IndexOf("::", index, StringComparison.Ordinal)) >= 0)
        {
            var start = index;
            while (start > 0 && SyntaxFacts.IsIdentifierPartCharacter(type[start - 1]))
            {
                start--;
            }
            if (start > 0 && type[start - 1] == '@')
            {
                start--;
            }
            if (start != index
                && (index - start != 6 || string.CompareOrdinal(type, start, "global", 0, 6) != 0))
            {
                (aliases ??= [with(StringComparer.Ordinal)]).Add(type.Substring(start, index - start));
            }
            index += 2;
        }
    }

    public static string Apply(string text, EquatableArray<string> aliases, CancellationToken cancellationToken)
    {
        if (aliases.Count == 0
            || !aliases.Any(alias => text.IndexOf(alias + "::", StringComparison.Ordinal) >= 0))
        {
            return text;
        }

        var root = CSharpSyntaxTree
            .ParseText(
                text,
                CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview),
                cancellationToken: cancellationToken)
            .GetCompilationUnitRoot(cancellationToken);
        var present = new HashSet<string>(
            root.Externs.Select(static item => CSharpIdentifier.Escape(item.Identifier.ValueText)),
            StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in root.DescendantNodes().OfType<AliasQualifiedNameSyntax>())
        {
            var alias = CSharpIdentifier.Escape(name.Alias.Identifier.ValueText);
            if (alias != "global"
                && aliases.Contains(alias)
                && !present.Contains(alias)
                && !name.Ancestors()
                    .OfType<BaseNamespaceDeclarationSyntax>()
                    .Any(ns => ns.Externs.Any(item => CSharpIdentifier.Escape(item.Identifier.ValueText) == alias)))
            {
                used.Add(alias);
            }
        }
        if (used.Count == 0)
        {
            return text;
        }

        var header = new StringBuilder();
        foreach (var alias in used.OrderBy(static alias => alias, StringComparer.Ordinal))
        {
            header.Append("extern alias ").Append(alias).Append(";\n");
        }
        return text.Insert(root.GetFirstToken().SpanStart, header.ToString());
    }
}
