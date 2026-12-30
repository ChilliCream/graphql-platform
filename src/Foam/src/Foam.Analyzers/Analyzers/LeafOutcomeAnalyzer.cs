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

    internal static void AnalyzeMethod(
        SyntaxNodeAnalysisContext context,
        KnownTypeSymbols symbols,
        INamedTypeSymbol marker)
    {
        if (StepExecution.FindMethod(context, marker) is { } method
            && StepExecution.FindLeafContract(method, symbols) is { } contract)
        {
            foreach (var outcome in BoundLeafOutcomes.Read(context, contract, symbols))
            {
                ReportUnclear(
                    context,
                    outcome,
                    method.ContainingType.ToDisplayString() + ".Execute",
                    method.ContainingType.TypeName(),
                    method.ReturnType,
                    symbols);
            }
        }
        else if (StepExecution.FindPrivateLeaf(context, symbols, out method) is
        { FailingPattern: null, Lambda: var lambda, ReturnsResult: { } returnsResult })
        {
            var step = method.ContainingType.GetStepIdentity().DisplayName + "." + method.Name;
            if (context.SemanticModel.GetSymbolInfo(lambda, context.CancellationToken).Symbol
                is not IMethodSymbol callback)
            {
                return;
            }
            foreach (var outcome in BoundLeafOutcomes.Read(context, lambda, symbols))
            {
                if (returnsResult)
                {
                    ReportUnclear(context, outcome, step, step, callback.ReturnType, symbols);
                }
                else if (outcome is
                {
                    Kind: BoundLeafOutcomes.OutcomeKind.Valid or BoundLeafOutcomes.OutcomeKind.NonConcreteError,
                    Expression: var failure,
                    Method.Name: "Error"
                })
                {
                    var value = ((INamedTypeSymbol)method.ReturnType).TypeArguments[0];
                    if (value.IsDefinition(symbols.Failure))
                    {
                        continue;
                    }
                    var result = $"Result<{value.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}>";
                    var task =
                        TaskName(callback.ReturnType)
                        ?? failure
                            .Ancestors()
                            .TakeWhile(node => node != lambda)
                            .OfType<InvocationExpressionSyntax>()
                            .Where(call => SymbolExtensions.NameOf(call.Expression) == "FromResult")
                            .Select(call =>
                                TaskName(context.SemanticModel.GetTypeInfo(call, context.CancellationToken).Type)
                            )
                            .FirstOrDefault(static name => name is not null);
                    if (task is not null)
                    {
                        result = $"{task}<{result}>";
                    }
                    var format = lambda.FirstAncestorOrSelf<InvocationExpressionSyntax>()?.Expression
                        is GenericNameSyntax
                            or MemberAccessExpressionSyntax { Name: GenericNameSyntax }
                        ? PrivateStepUsage_DroppedErrorWithTypeArguments
                        : PrivateStepUsage_DroppedError;
                    context.ReportDiagnostic(
                        FoamDiagnosticBuilder
                            .Create(Errors.UnclearLeafOutcome, failure.GetLocation())
                            .Step(step)
                            .What(string.Format(format, step, failure, result))
                            .BuildDiagnostic());
                }
            }
        }
    }

    private static string? TaskName(ITypeSymbol? type)
        => type is { Name: "Task" or "ValueTask" }
        && type.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks"
            ? type.Name
            : null;

    private static void ReportUnclear(
        SyntaxNodeAnalysisContext context,
        BoundLeafOutcomes.Outcome outcome,
        string step,
        string diagnosticStep,
        ITypeSymbol returnType,
        KnownTypeSymbols symbols)
    {
        if (outcome.Kind == BoundLeafOutcomes.OutcomeKind.Unclear)
        {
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
                .Step(diagnosticStep)
                .What(string.Format(LeafOutcomeAnalyzer_AnalyzeMethod_What, step))
                .Found(found);
            var type = context.SemanticModel.GetTypeInfo(expression, context.CancellationToken).Type;
            var result = returnType as INamedTypeSymbol;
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
