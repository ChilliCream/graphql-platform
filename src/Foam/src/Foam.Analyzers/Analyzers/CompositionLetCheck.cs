using Foam.Analyzers.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Finds the <c>let</c> values of a composition that no longer convert to the type that the emitted plan keeps them in,
/// because another generator changed their type after Foam wrote the plan.
/// </summary>
internal static class CompositionLetCheck
{
    public static IEnumerable<(ExpressionSyntax Value, ITypeSymbol Type, ITypeSymbol PlanType)> FindRejected(
        SemanticModel model,
        MethodDeclarationSyntax syntax,
        INamedTypeSymbol owner,
        SyntaxTree? planTree,
        CancellationToken cancellationToken)
    {
        var values = syntax.DescendantNodes().OfType<LetClauseSyntax>().Select(static let => let.Expression).ToArray();
        if (planTree is null || values.Length == 0)
        {
            yield break;
        }

        var path = PlanLowering.LineDirectiveFile(syntax.GetLocation().GetMappedLineSpan().Path);
        SemanticModel? plan = null;
        foreach (var helper in owner.GetMembers().OfType<IMethodSymbol>())
        {
            // The plan computes each value in a method that returns the type that Foam saw.
            if (!helper.Name.StartsWith("Execute_Let_", StringComparison.Ordinal)
                || helper.DeclaringSyntaxReferences.FirstOrDefault() is not { } reference
                || reference.SyntaxTree != planTree
                || reference.GetSyntax(cancellationToken) is not MethodDeclarationSyntax { Body: { } body }
                || body.Statements.LastOrDefault() is not ReturnStatementSyntax statement
                || FindValue(statement) is not { } value
                || model.GetTypeInfo(value, cancellationToken).Type is not { } type
                || model.Compilation.ClassifyConversion(type, helper.ReturnType).IsImplicit)
            {
                continue;
            }

            // The copy decides, because it reads an earlier value in the type of the plan and can still convert.
            plan ??= model.Compilation.GetSemanticModel(planTree);
            if (plan.GetDiagnostics(statement.Span, cancellationToken)
                    .Any(static diagnostic => diagnostic.DefaultSeverity == DiagnosticSeverity.Error))
            {
                yield return (value, type, helper.ReturnType);
            }
        }

        ExpressionSyntax? FindValue(ReturnStatementSyntax statement)
        {
            var directive = statement
                .GetLeadingTrivia()
                .Select(static trivia => trivia.GetStructure())
                .OfType<LineSpanDirectiveTriviaSyntax>()
                .FirstOrDefault(directive => !directive.ContainsDiagnostics && directive.File.ValueText == path);
            return directive is null
                ? null
                : values.FirstOrDefault(value =>
                    value.GetLocation().GetMappedLineSpan().Span.Start
                    == CompositionFactoryCheck.Position(directive.Start)
                );
        }
    }
}
