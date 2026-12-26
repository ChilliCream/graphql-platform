using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Reads the warning suppression in force at the authored Execute declaration.
/// </summary>
internal static class PragmaWarningScope
{
    public const string Disable = "#pragma warning disable";
    public const string Restore = "#pragma warning restore";

    private static readonly ConditionalWeakTable<SyntaxTree, WarningMap> s_maps = new();

    public static PlanNodeSourceInfo Read(
        PlanNodeSourceInfo source,
        MethodDeclarationSyntax method,
        CancellationToken cancellationToken)
    {
        var tree = method.SyntaxTree;
        if (!tree.GetRoot(cancellationToken).ContainsDirectives
            || s_maps.GetValue(tree, static tree => ReadMap(tree.GetRoot())).At(method.SpanStart)
                is not { DisableLine: { } disable } state)
        {
            return source;
        }

        // Directives inside Execute are rejected. All copies share the declaration's state.
        var directives = source.Scope.ToList();
        directives.Add(disable);
        if (state.RestoreLine is { } restore)
        {
            directives.Add(restore);
        }
        return source with { Scope = new(directives) };
    }

    private static WarningMap ReadMap(SyntaxNode root)
    {
        var entries = ImmutableArray.CreateBuilder<Entry>();
        var allDisabled = false;
        // Store only the ids that differ from the general suppression state.
        var exceptions = new SortedSet<string>(StringComparer.Ordinal);
        for (var directive = root.GetFirstDirective(); directive is not null; directive = directive.GetNextDirective())
        {
            if (directive is not PragmaWarningDirectiveTriviaSyntax { IsActive: true } warning
                || warning.WarningKeyword.IsMissing
                || warning.DisableOrRestoreKeyword.IsMissing)
            {
                continue;
            }

            var disabled = warning.DisableOrRestoreKeyword.IsKind(SyntaxKind.DisableKeyword);
            if (warning.ErrorCodes.Count == 0)
            {
                allDisabled = disabled;
                exceptions.Clear();
            }
            else
            {
                foreach (var code in warning.ErrorCodes)
                {
                    if (code.IsMissing || code.ContainsDiagnostics)
                    {
                        continue;
                    }

                    var id = code switch
                    {
                        LiteralExpressionSyntax { Token.Value: int number } => "CS"
                            + number.ToString("D4", CultureInfo.InvariantCulture),
                        IdentifierNameSyntax name => name.Identifier.ValueText,
                        _ => null
                    };
                    if (id is not null)
                    {
                        if (disabled == allDisabled)
                        {
                            exceptions.Remove(id);
                        }
                        else
                        {
                            exceptions.Add(id);
                        }
                    }
                }
            }

            var ids = exceptions.Count == 0 ? null : string.Join(", ", exceptions.Select(CSharpIdentifier.Escape));
            entries.Add(
                new(
                    warning.Span.End,
                    allDisabled ? Disable
                        : ids is null ? null : Disable + " " + ids,
                    allDisabled && ids is not null ? Restore + " " + ids : null));
        }
        return new(entries.ToImmutable());
    }

    private sealed class WarningMap(ImmutableArray<Entry> entries)
    {
        public Entry? At(int position)
        {
            var low = 0;
            var high = entries.Length;
            while (low < high)
            {
                var mid = low + (high - low) / 2;
                if (entries[mid].Position <= position)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }
            return low != 0 && entries[low - 1].DisableLine is not null ? entries[low - 1] : null;
        }
    }

    private readonly record struct Entry(int Position, string? DisableLine, string? RestoreLine);
}
