using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Suppresses warnings that do not apply to Foam's runtime binding of step endpoints.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StepEndpointSuppressor : DiagnosticSuppressor
{
    private static readonly SuppressionDescriptor s_binding = new(
        "FOAMSPR007",
        "RDG015",
        "The Foam overload binds the request using its runtime delegate factory.");

    private static readonly SuppressionDescriptor s_default = new(
        "FOAMSPR008",
        "CS9099",
        "ASP.NET Core reads the default value from the handler method.");

    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions => [s_binding, s_default];

    public override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        if (KnownTypeSymbols.GetOrCreate(context.Compilation).StepEndpointExtensions is not { } extensions)
        {
            return;
        }

        var cancellationToken = context.CancellationToken;
        foreach (var diagnostic in context.ReportedDiagnostics)
        {
            if (diagnostic.Location.SourceTree is not { } tree)
            {
                continue;
            }

            var model = context.GetSemanticModel(tree);
            var site = tree.GetRoot(cancellationToken)
                .FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            var call = site.AncestorsAndSelf()
                .OfType<InvocationExpressionSyntax>()
                .FirstOrDefault(StepEndpointSyntax.IsMapping);
            if (call is not null
                && model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol method
                && SymbolEqualityComparer.Default.Equals(method.ContainingType, extensions))
            {
                var suppression = diagnostic.Id switch
                {
                    "RDG015" => s_binding,
                    "CS9099" when IsHandlerParameter(site, call) => s_default,
                    _ => null
                };
                if (suppression is not null)
                {
                    context.ReportSuppression(Suppression.Create(suppression, diagnostic));
                }
            }
        }
    }

    private static bool IsHandlerParameter(SyntaxNode site, InvocationExpressionSyntax call)
        => site.FirstAncestorOrSelf<ParameterSyntax>() is { Parent.Parent: ParenthesizedLambdaExpressionSyntax lambda }
        && StepEndpointSyntax.GetHandler(call)?.Span == lambda.Span;
}
