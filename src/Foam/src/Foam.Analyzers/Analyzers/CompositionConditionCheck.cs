using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Finds the conditions of a composition that the emitted plan cannot test, because generated code changed the type of
/// an operand after Foam wrote the plan.
/// </summary>
internal static class CompositionConditionCheck
{
    public static IEnumerable<(ExpressionSyntax Condition, ITypeSymbol Type)> FindRejected(
        SemanticModel model,
        MethodDeclarationSyntax syntax,
        SyntaxTree? planTree,
        CancellationToken cancellationToken)
    {
        // The plan has no choice for a conditional inside another condition.
        var changed = syntax
            .DescendantNodes(static node =>
                node.Parent is not ConditionalExpressionSyntax conditional || conditional.Condition != node
            )
            .OfType<ConditionalExpressionSyntax>()
            .Select(conditional =>
                (Conditional: conditional, Type: model.GetTypeInfo(conditional.Condition, cancellationToken).Type)
            )
            .Where(static item => item.Type is { SpecialType: not SpecialType.System_Boolean })
            .ToArray();
        if (planTree is null || changed.Length == 0)
        {
            return [];
        }

        // The innermost conditional around a copy is the last one.
        var path = PlanLowering.LineDirectiveFile(syntax.GetLocation().GetMappedLineSpan().Path);
        var prefix = PrivateCompositionNames.HelperPrefix(syntax.Identifier.ValueText);
        return FindRejectedCopies(model.Compilation, planTree, path, prefix, cancellationToken)
            .Select(copy => changed.LastOrDefault(item => Contains(item.Conditional, copy)))
            .Where(static item => item.Type is not null)
            .Distinct()
            .Select(static item => (item.Conditional.Condition, item.Type!));
    }

    // Finds the authored start of each copy whose condition the plan cannot use. The copy of a condition returns it as a
    // 'bool'. The copy of a branch states it in a call that C# removes, but a dynamic argument keeps that call, which
    // throws. A copy that never runs also states 'false'.
    private static IEnumerable<LinePosition> FindRejectedCopies(
        Compilation compilation,
        SyntaxTree planTree,
        string path,
        string prefix,
        CancellationToken cancellationToken)
    {
        var plan = compilation.GetSemanticModel(planTree);
        var boolean = compilation.GetSpecialType(SpecialType.System_Boolean);
        foreach (var method in planTree.GetRoot(cancellationToken).DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            if (method.Body is { } body
                && (ReturnsRejectedCondition(method, body) || StatesRejectedCondition(body))
                && FindDirective(method) is { } directive)
            {
                yield return CompositionFactoryCheck.Position(directive.Start);
            }
        }

        bool ReturnsRejectedCondition(MethodDeclarationSyntax method, BlockSyntax body)
            => method.Identifier.ValueText.StartsWith(prefix + "Condition", StringComparison.Ordinal)
            && method.ReturnType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.BoolKeyword }
            && body.Statements.LastOrDefault() is ReturnStatementSyntax { Expression: { } condition }
            && !plan.ClassifyConversion(condition, boolean).IsImplicit;

        bool StatesRejectedCondition(BlockSyntax body)
        {
            var stated = body.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Where(static call =>
                    call.Expression is IdentifierNameSyntax { Identifier.ValueText: var name }
                    && name.StartsWith("__FoamAssume", StringComparison.Ordinal)
                )
                .Select(static call => call.ArgumentList.Arguments[0].Expression)
                .ToArray();
            var neverRuns = stated.Any(static condition => condition.IsKind(SyntaxKind.FalseLiteralExpression));
            return stated
                .Select(condition => plan.ClassifyConversion(condition, boolean))
                .Any(conversion => !conversion.IsImplicit || conversion.IsDynamic && !neverRuns);
        }

        LineSpanDirectiveTriviaSyntax? FindDirective(MethodDeclarationSyntax method)
            => method
                .DescendantTrivia()
                .Select(static trivia => trivia.GetStructure())
                .OfType<LineSpanDirectiveTriviaSyntax>()
                .FirstOrDefault(directive => !directive.ContainsDiagnostics && directive.File.ValueText == path);
    }

    private static bool Contains(ConditionalExpressionSyntax conditional, LinePosition copy)
    {
        return IsIn(conditional.Condition) || IsIn(conditional.WhenTrue) || IsIn(conditional.WhenFalse);

        bool IsIn(ExpressionSyntax part)
        {
            var span = part.GetLocation().GetMappedLineSpan().Span;
            return span.Start <= copy && copy < span.End;
        }
    }
}
