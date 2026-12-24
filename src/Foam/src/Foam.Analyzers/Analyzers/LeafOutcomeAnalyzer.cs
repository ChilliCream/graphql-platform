using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Reports unclear outcomes in the final binding of a leaf.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LeafOutcomeAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Errors.UnclearLeafOutcome];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(static start =>
        {
            var symbols = KnownTypeSymbols.GetOrCreate(start.Compilation);
            if (symbols.StepMarker is { } marker)
            {
                start.RegisterSyntaxNodeAction(
                    context => AnalyzeMethod(context, symbols, marker),
                    SyntaxKind.MethodDeclaration);
            }
        });
    }

    private static void AnalyzeMethod(
        SyntaxNodeAnalysisContext context,
        KnownTypeSymbols symbols,
        INamedTypeSymbol marker)
    {
        if (StepExecution.FindMethod(context, marker) is not { } method
            || StepExecution.FindLeafContract(method, symbols) is not { } contract)
        {
            return;
        }

        foreach (var outcome in BoundLeafOutcomes.Read(context, contract, symbols))
        {
            if (outcome.Kind != BoundLeafOutcomes.OutcomeKind.Unclear)
            {
                continue;
            }
            var step = method.ContainingType.ToDisplayString();
            var expression = outcome.Expression;
            var path =
                expression.FirstAncestorOrSelf<SwitchExpressionArmSyntax>() is { } arm ? $"{arm.Pattern} arm"
                : expression.Parent is ConditionalExpressionSyntax choice
                    ? $"{choice.Condition} is {(choice.WhenTrue == expression ? "true" : "false")}"
                : expression.FirstAncestorOrSelf<ReturnStatementSyntax>() is not null ? "return" : "expression body";
            var diagnostic = FoamDiagnosticBuilder
                .Create(Errors.UnclearLeafOutcome, expression.GetLocation())
                .Step(method.ContainingType.TypeName())
                .What($"'{step}.Execute' returns an unclear outcome.")
                .Found($"Found '{expression}' on the '{path}' path.");
            var type = context.SemanticModel.GetTypeInfo(expression, context.CancellationToken).Type;
            var result = method.ReturnType as INamedTypeSymbol;
            if (result is not null && result.IsTask())
            {
                result = result.TypeArguments[0] as INamedTypeSymbol;
            }
            if (result?.TypeArguments.FirstOrDefault() is { } value
                && type is not null
                && SymbolEqualityComparer.Default.Equals(type, value))
            {
                var fix = value.IsDefinition(symbols.Unit)
                    ? "global::Foam.Flow.Ok()"
                    : $"global::Foam.Flow.Ok({expression})";
                diagnostic.FixWithMessage(fix, $"Return the explicit Foam outcome: '{fix}'.");
            }
            else
            {
                diagnostic.Guide(
                    "Return an explicit Foam outcome: use 'Ok(value)' for success or 'Error(error)' for failure, with the actual payload.");
            }
            context.ReportDiagnostic(diagnostic.Avoid("Do not return a default result.").BuildDiagnostic());
        }
    }
}
