using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using static Foam.Analyzers.AnalyzerResources;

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
            var found =
                expression.FirstAncestorOrSelf<SwitchExpressionArmSyntax>() is { } arm
                    ? string.Format(LeafOutcomeAnalyzer_AnalyzeMethod_FoundArm, expression, arm.Pattern)
                : expression.Parent is ConditionalExpressionSyntax choice
                    ? string.Format(
                        choice.WhenTrue == expression
                            ? LeafOutcomeAnalyzer_AnalyzeMethod_FoundTrue
                            : LeafOutcomeAnalyzer_AnalyzeMethod_FoundFalse,
                        expression,
                        choice.Condition)
                : string.Format(
                    expression.FirstAncestorOrSelf<ReturnStatementSyntax>() is not null
                        ? LeafOutcomeAnalyzer_AnalyzeMethod_FoundReturn
                        : LeafOutcomeAnalyzer_AnalyzeMethod_FoundExpressionBody,
                    expression);
            var diagnostic = FoamDiagnosticBuilder
                .Create(Errors.UnclearLeafOutcome, expression.GetLocation())
                .Step(method.ContainingType.TypeName())
                .What(string.Format(LeafOutcomeAnalyzer_AnalyzeMethod_What, step))
                .Found(found);
            var type = context.SemanticModel.GetTypeInfo(expression, context.CancellationToken).Type;
            var result = method.ReturnType as INamedTypeSymbol;
            if (result?.IsTask() == true)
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
                diagnostic.FixWithMessage(fix, string.Format(LeafOutcomeAnalyzer_AnalyzeMethod_Fix, fix));
            }
            else
            {
                diagnostic.Guide(LeafOutcomeAnalyzer_AnalyzeMethod_Guide);
            }
            context.ReportDiagnostic(diagnostic.Avoid(LeafOutcomeAnalyzer_AnalyzeMethod_Avoid).BuildDiagnostic());
        }
    }
}
