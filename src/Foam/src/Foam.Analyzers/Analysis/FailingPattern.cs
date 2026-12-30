using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Finds a pattern that makes Roslyn throw in its nullable analysis, such as <c>Pair and object and (7, 1)</c> for a
/// value of a union type. When Roslyn throws inside a lambda, it returns the variables of that lambda to its pool
/// twice. Each later analysis of a lambda in the process can then fail, also in another compilation. Code with such a
/// pattern must therefore not be bound with nullable analysis.
/// </summary>
internal static class FailingPattern
{
    public const string Rejection = "failing pattern";

    public static FoamDiagnosticBuilder Reject(
        Location location,
        string owner,
        string expression,
        (string Type, string Name)? from = null)
        => FoamDiagnosticBuilder
            .Create(Errors.UnrecognizedPlanConstruct, location)
            .Step(owner)
            .What(string.Format(FailingPattern_Reject_What, owner, expression))
            .Found(
                from is { } source
                    ? string.Format(FailingPattern_UntypedFrom_Found, source.Type, source.Name)
                    : FailingPattern_Reject_Found)
            .Guide(
                from is { } range
                    ? string.Format(FailingPattern_UntypedFrom_Guide, range.Name)
                    : FailingPattern_Reject_Guide);

    public static (SyntaxNode Node, SemanticModel Model, MethodDeclarationSyntax Method)? Find(
        SemanticModel model,
        MethodDeclarationSyntax method,
        CancellationToken cancellationToken,
        BlockSyntax? body = null,
        bool inspectQuerySources = false)
    {
        if (FindPattern(model, method, cancellationToken, body) is { } pattern)
        {
            return pattern;
        }

        return inspectQuerySources && OperationBinding.FindUntypedSource(model, method, cancellationToken) is { } source
            ? (source, model, method)
            : null;
    }

    private static (SyntaxNode Node, SemanticModel Model, MethodDeclarationSyntax Method)? FindPattern(
        SemanticModel model,
        MethodDeclarationSyntax method,
        CancellationToken cancellationToken,
        BlockSyntax? body)
    {
        var patterns = ReadCandidates((SyntaxNode?)body ?? method);
        if (patterns.Length == 0)
        {
            return null;
        }

        var copy = CopyWithoutNullableAnalysis(
            model.Compilation,
            method,
            body is null ? method : WithBody(method, body),
            cancellationToken);
        var copies = ReadCandidates(copy.Method);
        for (var i = 0; i < patterns.Length; i++)
        {
            var value = copies[i].Parent switch
            {
                IsPatternExpressionSyntax match => match.Expression,
                SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax match } => match.GoverningExpression,
                _ => copies[i].FirstAncestorOrSelf<SwitchStatementSyntax>()!.Expression
            };
            if (copy.Model.GetTypeInfo(value, cancellationToken).Type is { TypeKind: not TypeKind.Error } type
                && Fails(model, method, type, patterns[i], cancellationToken))
            {
                return (patterns[i], copy.Model, copy.Method);
            }
        }
        return null;
    }

    // Roslyn fails only behind a second 'and', so nearly all code ends here.
    private static PatternSyntax[] ReadCandidates(SyntaxNode node)
        => node.DescendantNodes()
            .OfType<PatternSyntax>()
            .Where(static pattern =>
                pattern.Parent is IsPatternExpressionSyntax or SwitchExpressionArmSyntax or CasePatternSwitchLabelSyntax
                && pattern.DescendantNodesAndSelf().Count(static part => part.IsKind(SyntaxKind.AndPattern)) > 1
            )
            .ToArray();

    // The type of the matched value, read where Roslyn does not run the analysis that can throw.
    private static (SemanticModel Model, MethodDeclarationSyntax Method) CopyWithoutNullableAnalysis(
        Compilation compilation,
        MethodDeclarationSyntax method,
        MethodDeclarationSyntax replacement,
        CancellationToken cancellationToken)
    {
        var marker = new SyntaxAnnotation();
        var disable = SyntaxFactory.NullableDirectiveTrivia(
            SyntaxFactory.Token(SyntaxKind.DisableKeyword),
            isActive: true);
        var copy = replacement
            .ReplaceTrivia(
                replacement
                    .DescendantTrivia()
                    .Where(static trivia => trivia.IsKind(SyntaxKind.NullableDirectiveTrivia)),
                static (_, _) => default)
            .WithLeadingTrivia(SyntaxFactory.Trivia(disable))
            .WithAdditionalAnnotations(marker);
        var tree = method.SyntaxTree;
        var changed = tree.WithRootAndOptions(tree.GetRoot(cancellationToken).ReplaceNode(method, copy), tree.Options);
        return (
            compilation.ReplaceSyntaxTree(tree, changed).GetSemanticModel(changed),
            (MethodDeclarationSyntax)changed.GetRoot(cancellationToken).GetAnnotatedNodes(marker).Single());
    }

    // Tries the pattern outside of a lambda, where a failure leaves nothing behind.
    private static bool Fails(
        SemanticModel model,
        MethodDeclarationSyntax method,
        ITypeSymbol type,
        PatternSyntax pattern,
        CancellationToken cancellationToken)
    {
        // A variable, because C# does not look at the pattern when it matches the constant default of a class.
        var name = SyntaxFactory.Identifier("__foamValue");
        var match = SyntaxFactory.IsPatternExpression(SyntaxFactory.IdentifierName(name), pattern);
        var probe = WithBody(
            method,
            SyntaxFactory.Block(
                SyntaxFactory.LocalDeclarationStatement(
                    SyntaxFactory.VariableDeclaration(
                        SyntaxFactory.ParseTypeName(GeneratedTypeNames.For(model.Compilation).Format(type)),
                        SyntaxFactory.SingletonSeparatedList(
                            SyntaxFactory.VariableDeclarator(
                                name,
                                argumentList: null,
                                SyntaxFactory.EqualsValueClause(
                                    SyntaxFactory.PostfixUnaryExpression(
                                        SyntaxKind.SuppressNullableWarningExpression,
                                        SyntaxFactory.LiteralExpression(SyntaxKind.DefaultLiteralExpression))))))),
                SyntaxFactory.ExpressionStatement(match)));
        var position = method.Body?.OpenBraceToken.Span.End ?? method.ExpressionBody!.Expression.SpanStart;
        if (!model.TryGetSpeculativeSemanticModelForMethodBody(position, probe, out var speculative))
        {
            return false;
        }

        var probed = (ExpressionStatementSyntax)probe.Body!.Statements[1];
        try
        {
            // Only whether the call throws matters.
            _ = speculative.GetTypeInfo(probed.Expression, cancellationToken);
            return false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return true;
        }
    }

    private static MethodDeclarationSyntax WithBody(MethodDeclarationSyntax method, BlockSyntax body)
        => method.WithExpressionBody(null).WithSemicolonToken(default).WithBody(body);
}
