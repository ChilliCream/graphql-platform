using System.Collections.Immutable;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Applies authored per-file warning suppressions to plan copies and gives a lowered
/// error switch's mapped copy ownership of its compiler exhaustiveness diagnostics.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MappedCopySuppressor : DiagnosticSuppressor
{
    private static readonly SuppressionDescriptor s_missing = new(
        "FOAMSPR001",
        "CS8509",
        "The authored switch and its plan copy share one exhaustiveness check.");
    private static readonly SuppressionDescriptor s_guarded = new(
        "FOAMSPR002",
        "CS8846",
        "The authored switch and its plan copy share one exhaustiveness check.");

    private static readonly ImmutableArray<SuppressionDescriptor> s_suppressions =
    [
        s_missing,
        s_guarded,
        .. CompilerWarningSuppressions.ById.Values
    ];

    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions => s_suppressions;

    public override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        var cancellationToken = context.CancellationToken;
        var authored = new Dictionary<SwitchSite, (List<Diagnostic> Diagnostics, bool BelowWarning)>();
        var generated = new List<(SwitchSite Site, Diagnostic Diagnostic)>();
        var options = context.Compilation.Options.SyntaxTreeOptionsProvider;
        Dictionary<string, SyntaxTree?>? authoredTrees = null;
        Dictionary<SyntaxTree, List<TextSpan>>? copies = null;
        foreach (var diagnostic in context.ReportedDiagnostics)
        {
            if (diagnostic.IsSuppressed || diagnostic.Location.SourceTree is not { } tree)
            {
                continue;
            }

            if (diagnostic.Id is not ("CS8509" or "CS8846"))
            {
                if (options is not null
                    && diagnostic.DefaultSeverity == DiagnosticSeverity.Warning
                    && IsPlanTree(tree, cancellationToken)
                    && diagnostic.Location.GetMappedLineSpan() is { HasMappedPath: true } mapped
                    && CompilerWarningSuppressions.ById.TryGetValue(diagnostic.Id, out var descriptor)
                    && IsDisabledInAuthoredFile(context, options, mapped.Path, diagnostic.Id, ref authoredTrees)
                    && IsInCopy(tree, diagnostic.Location.SourceSpan.Start, copies ??= [], cancellationToken))
                {
                    context.ReportSuppression(Suppression.Create(descriptor, diagnostic));
                }
                continue;
            }

            if (tree.GetRoot(cancellationToken).FindToken(diagnostic.Location.SourceSpan.Start).Parent
                is not SwitchExpressionSyntax expression)
            {
                continue;
            }

            if (IsPlanTree(tree, cancellationToken))
            {
                if (ReadCopy(expression) is { } copy)
                {
                    generated.Add((copy, diagnostic));
                }
            }
            else if (HandlerRules.OwnsExhaustiveness(
                    expression,
#pragma warning disable RS1030 // Suppressors have no syntax-node context supplying the semantic model.
                    context.Compilation.GetSemanticModel(tree),
#pragma warning restore RS1030
                    KnownTypeSymbols.GetOrCreate(context.Compilation),
                    cancellationToken))
            {
                Suppress(context, diagnostic);
            }
            else if (IsInErrorHandler(expression))
            {
                var site = ReadAuthored(expression);
                if (!authored.TryGetValue(site, out var entry))
                {
                    entry.Diagnostics = [];
                }
                entry.Diagnostics.Add(diagnostic);
                entry.BelowWarning |= diagnostic.Severity < DiagnosticSeverity.Warning;
                authored[site] = entry;
            }
        }

        if (authored.Count != 0)
        {
            HashSet<string>? rejectedSwitches = null;
            foreach (var tree in context.Compilation.SyntaxTrees)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsGeneratedTree(tree, "Foam.RejectedPlan.", cancellationToken))
                {
                    foreach (var trivia in tree.GetRoot(cancellationToken).GetLeadingTrivia())
                    {
                        if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia))
                        {
                            (rejectedSwitches ??= new(StringComparer.Ordinal)).Add(trivia.ToString());
                        }
                    }
                    continue;
                }

                if (!IsPlanTree(tree, cancellationToken))
                {
                    continue;
                }

                foreach (
                    var expression in tree.GetRoot(cancellationToken)
                        .DescendantNodes()
                        .OfType<SwitchExpressionSyntax>())
                {
                    if (ReadCopy(expression) is { } copy
                        && authored.TryGetValue(copy, out var entry))
                    {
                        foreach (var diagnostic in entry.Diagnostics)
                        {
                            Suppress(context, diagnostic);
                        }
                        // Keep the authored severity even after suppressing the authored reports.
                        entry.Diagnostics.Clear();
                    }
                }
            }
            if (rejectedSwitches is not null)
            {
                foreach (var (diagnostics, _) in authored.Values)
                {
                    foreach (var diagnostic in diagnostics)
                    {
                        var location = diagnostic.Location;
                        if (rejectedSwitches.Contains(
                                RejectedPlanFileBuilder.ErrorSwitchMarker(
                                    location.SourceTree!.FilePath,
                                    location.SourceSpan.Start)))
                        {
                            Suppress(context, diagnostic);
                        }
                    }
                }
            }
        }

        foreach (var (site, diagnostic) in generated)
        {
            if (FindAuthoredTree(context, site) is { } tree
                    && (
                        !authored.TryGetValue(site, out var entry)
                        || entry.BelowWarning
                        || context.Compilation.Options.SyntaxTreeOptionsProvider?.TryGetDiagnosticValue(
                            tree,
                            diagnostic.Id,
                            cancellationToken,
                            out var severity) == true
                            && severity
                                is ReportDiagnostic.Suppress
                                    or ReportDiagnostic.Hidden
                                    or ReportDiagnostic.Info)
                || options is not null
                    && diagnostic.Location.SourceTree is { } plan
                    && IsInCopy(plan, diagnostic.Location.SourceSpan.Start, copies ??= [], cancellationToken)
                    && IsDisabledInAuthoredFile(context, options, site.Path, diagnostic.Id, ref authoredTrees))
            {
                Suppress(context, diagnostic);
            }
        }
    }

    private static bool IsInCopy(
        SyntaxTree tree,
        int position,
        Dictionary<SyntaxTree, List<TextSpan>> copies,
        CancellationToken cancellationToken)
    {
        if (!copies.TryGetValue(tree, out var regions))
        {
            regions = [];
            copies.Add(tree, regions);
            int? start = null;
            var inHelper = false;
            var root = tree.GetRoot(cancellationToken);
            for (
                var directive = root.GetFirstDirective();
                directive is not null;
                directive = directive.GetNextDirective())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!directive.IsActive
                    || directive is not (LineDirectiveTriviaSyntax or LineSpanDirectiveTriviaSyntax))
                {
                    continue;
                }

                if (start is { } copyStart)
                {
                    regions.Add(TextSpan.FromBounds(copyStart, directive.SpanStart));
                }

                if (directive is LineSpanDirectiveTriviaSyntax)
                {
                    // Copies start with a block or return. Rewritten copies can have more span
                    // directives inside them. The mapped catch rethrow starts neither form.
                    inHelper |= directive.ParentTrivia.Token.Parent is BlockSyntax or ReturnStatementSyntax;
                    start = inHelper ? directive.FullSpan.End : null;
                }
                else
                {
                    // Rewriting a copy can hide inserted tokens before resuming span mapping.
                    inHelper &= ((LineDirectiveTriviaSyntax)directive).Line.IsKind(SyntaxKind.HiddenKeyword);
                    start = null;
                }
            }
        }

        foreach (var region in regions)
        {
            if (region.Start > position)
            {
                break;
            }

            if (region.Contains(position))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDisabledInAuthoredFile(
        SuppressionAnalysisContext context,
        SyntaxTreeOptionsProvider options,
        string path,
        string id,
        ref Dictionary<string, SyntaxTree?>? authoredTrees)
    {
        var cancellationToken = context.CancellationToken;
        if (authoredTrees is null)
        {
            authoredTrees = new(StringComparer.Ordinal);
            foreach (var tree in context.Compilation.SyntaxTrees)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsPlanTree(tree, cancellationToken)
                    || options.IsGenerated(tree, cancellationToken) == GeneratedKind.MarkedGenerated)
                {
                    continue;
                }

                var key = PlanLowering.LineDirectiveFile(tree.FilePath);
                // A #line path can be ambiguous (for example, after sanitizing file names).
                authoredTrees[key] = authoredTrees.ContainsKey(key) ? null : tree;
            }
        }

        return authoredTrees.TryGetValue(path, out var authoredTree)
            && authoredTree is not null
            && options.TryGetDiagnosticValue(authoredTree, id, cancellationToken, out var severity)
            && severity == ReportDiagnostic.Suppress;
    }

    private static SyntaxTree? FindAuthoredTree(SuppressionAnalysisContext context, SwitchSite site)
    {
        foreach (var tree in context.Compilation.SyntaxTrees)
        {
            if (PlanLowering.LineDirectiveFile(tree.FilePath) != site.Path
                || IsPlanTree(tree, context.CancellationToken))
            {
                continue;
            }
            var lines = tree.GetText(context.CancellationToken).Lines;
            if (site.Keyword.Line < lines.Count
                && site.Keyword.Character < lines[site.Keyword.Line].Span.Length
                && tree.GetRoot(context.CancellationToken).FindToken(lines.GetPosition(site.Keyword)).Parent
                    is SwitchExpressionSyntax expression
                && IsInErrorHandler(expression)
                && ReadAuthored(expression) == site)
            {
                return tree;
            }
        }
        return null;
    }

    private static bool IsInErrorHandler(SwitchExpressionSyntax expression)
    {
        foreach (var lambda in expression.Ancestors().OfType<LambdaExpressionSyntax>())
        {
            ExpressionSyntax argument = lambda;
            while (argument.Parent is ParenthesizedExpressionSyntax parentheses)
            {
                argument = parentheses;
            }
            if (argument.Parent
                    is ArgumentSyntax
                    {
                        Parent.Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member }
                    }
                && CompositionOperationTable.Has(
                    member.Name.Identifier.ValueText,
                    CompositionOperationFlags.ErrorHandler))
            {
                return true;
            }
        }
        return false;
    }

    private static SwitchSite ReadAuthored(SwitchExpressionSyntax expression)
        => new(
            PlanLowering.LineDirectiveFile(expression.SyntaxTree.FilePath),
            expression.GetFirstToken().GetLocation().GetLineSpan().StartLinePosition,
            expression.SwitchKeyword.GetLocation().GetLineSpan().StartLinePosition,
            expression.CloseBraceToken.GetLocation().GetLineSpan().EndLinePosition);

    private static SwitchSite? ReadCopy(SwitchExpressionSyntax expression)
    {
        var first = expression.GetFirstToken().GetLocation().GetMappedLineSpan();
        var keyword = expression.SwitchKeyword.GetLocation().GetMappedLineSpan();
        var end = expression.CloseBraceToken.GetLocation().GetMappedLineSpan();
        return keyword.HasMappedPath && first.Path == keyword.Path && end.Path == keyword.Path
            ? new(keyword.Path, first.StartLinePosition, keyword.StartLinePosition, end.EndLinePosition)
            : null;
    }

    private static bool IsPlanTree(SyntaxTree tree, CancellationToken cancellationToken)
        => IsGeneratedTree(tree, "Foam.PlanNodes.", cancellationToken);

    private static bool IsGeneratedTree(SyntaxTree tree, string prefix, CancellationToken cancellationToken)
    {
        var path = tree.FilePath;
        var start = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1;
        return start > 0
            && path.IndexOf(prefix, start, StringComparison.Ordinal) == start
            && path.EndsWith(".g.cs", StringComparison.Ordinal)
            && HasGeneratorDirectory(path.AsSpan(0, start - 1))
            && tree.GetText(cancellationToken).Lines[0].ToString() == "// <auto-generated/>";
    }

    private static bool HasGeneratorDirectory(ReadOnlySpan<char> directory)
    {
        var separator = directory.LastIndexOfAny('/', '\\');
        if (separator < 0
            || !directory.Slice(separator + 1).SequenceEqual("Foam.Analyzers.FoamGenerator".AsSpan()))
        {
            return false;
        }

        directory = directory.Slice(0, separator);
        return directory.Slice(directory.LastIndexOfAny('/', '\\') + 1).SequenceEqual("Foam.Analyzers".AsSpan());
    }

    private static void Suppress(SuppressionAnalysisContext context, Diagnostic diagnostic)
        => context.ReportSuppression(Suppression.Create(diagnostic.Id == "CS8509" ? s_missing : s_guarded, diagnostic));

    private readonly record struct SwitchSite(string Path, LinePosition Start, LinePosition Keyword, LinePosition End);
}
