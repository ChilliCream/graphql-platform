using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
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
        if (StepExecution.FindMethod(context, marker) is { } method)
        {
            var step = method.ContainingType.ToDisplayString() + ".Execute";
            if (StepExecution.FindLeafContract(method, symbols) is { } contract)
            {
                foreach (var outcome in BoundLeafOutcomes.Read(context, contract, symbols))
                {
                    ReportUnclear(context, outcome, step, method.ContainingType.TypeName(), method.ReturnType, symbols);
                }
            }
            else if (!StepExecution.IsComposition(context, method, symbols)
                && method.ContainingType.HasAttribute(symbols.StepContractAttribute)
                && !LeafOutcomes.ReturnsOutcome(method.ReturnType, symbols)
                && context.Node is MethodDeclarationSyntax syntax
                && FailingPattern.Find(context.SemanticModel, syntax, context.CancellationToken) is null)
            {
                ReportDropped(
                    context,
                    syntax,
                    step,
                    method.ReturnType,
                    ValueOf(method.ReturnType, marker, symbols),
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
            if (returnsResult)
            {
                foreach (var outcome in BoundLeafOutcomes.Read(context, lambda, symbols))
                {
                    ReportUnclear(context, outcome, step, step, callback.ReturnType, symbols);
                }
            }
            else
            {
                ReportDropped(
                    context,
                    lambda,
                    step,
                    callback.ReturnType,
                    ((INamedTypeSymbol)method.ReturnType).TypeArguments[0],
                    symbols);
            }
        }
    }

    private static ITypeSymbol? ValueOf(ITypeSymbol returnType, INamedTypeSymbol marker, KnownTypeSymbols symbols)
    {
        return ExecutionMethod.TaskKind(returnType) != ExecutionMethodKind.Sync
                ? ((INamedTypeSymbol)returnType).TypeArguments.FirstOrDefault() ?? Unit()
            : returnType.SpecialType == SpecialType.System_Void ? Unit() : returnType;

        INamedTypeSymbol? Unit()
            => symbols.Unit.FirstOrDefault(type =>
                SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, marker.ContainingAssembly)
            );
    }

    private static void ReportDropped(
        SyntaxNodeAnalysisContext context,
        SyntaxNode body,
        string step,
        ITypeSymbol returnType,
        ITypeSymbol? value,
        KnownTypeSymbols symbols)
    {
        if (value is null
            || value.IsDefinition(symbols.Result)
            || value.IsDefinition(symbols.Failure))
        {
            return;
        }

        var model = context.SemanticModel;
        var token = context.CancellationToken;
        var reader = new LeafOutcomes(model, symbols, token);
        var noValue =
            returnType.SpecialType == SpecialType.System_Void
            || returnType is INamedTypeSymbol { Arity: 0 }
                && ExecutionMethod.TaskKind(returnType) != ExecutionMethodKind.Sync;
        var stepResult = symbols.StepMarker!.ContainingAssembly.GetTypeByMetadataName("Foam.IStepResult`2");
        ExpressionSyntax? dropped = null;
        ITypeSymbol? droppedType = null;
        foreach (var outcome in reader.ReadBound(body, droppingResult: true, noValue: noValue))
        {
            if (model.GetTypeInfo(outcome, token).Type is not { } type)
            {
                continue;
            }
            var carried = type.IsTask() ? ((INamedTypeSymbol)type).TypeArguments[0] : type;
            if ((!IsResult(carried) && !(noValue && carried is IArrayTypeSymbol array && IsResult(array.ElementType)))
                || (!noValue && !ErasesResult(outcome))
                || outcome is InvocationExpressionSyntax call
                    && CompositionOperations.IsOkOfStep(
                        model.GetSymbolInfo(call, token).Symbol as IMethodSymbol,
                        symbols))
            {
                continue;
            }
            if (type.IsDefinition(symbols.Failure))
            {
                dropped = outcome;
                droppedType = type;
                break;
            }
            if (dropped is null)
            {
                dropped = outcome;
                droppedType = type;
            }
        }
        if (dropped is null || droppedType is null)
        {
            return;
        }

        var signature = ResultTypeFor(context, dropped, droppedType, returnType, value, symbols)
            .ToMinimalDisplayString(model, body.SpanStart);
        var format =
            body is not LambdaExpressionSyntax ? LeafOutcomeAnalyzer_DroppedResult_Execute
            : body.FirstAncestorOrSelf<InvocationExpressionSyntax>()?.Expression
                is GenericNameSyntax
                    or MemberAccessExpressionSyntax { Name: GenericNameSyntax }
                ? PrivateStepUsage_DroppedErrorWithTypeArguments : PrivateStepUsage_DroppedError;
        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.UnclearLeafOutcome, dropped.GetLocation())
            .Step(step)
            .What(string.Format(format, step, dropped, signature));
        var expressionBody = body is MethodDeclarationSyntax method
            ? method.ExpressionBody?.Expression
            : ((LambdaExpressionSyntax)body).ExpressionBody;
        if (returnType.SpecialType == SpecialType.System_Void && expressionBody is not null)
        {
            diagnostic.Guide(string.Format(LeafOutcomeAnalyzer_DroppedResult_Discard, expressionBody));
        }
        else if (!reader.ReadBound(body).All(IsExplicitOutcome))
        {
            var success = value.IsDefinition(symbols.Unit)
                ? "Ok()"
                : $"Ok<{value.ToMinimalDisplayString(model, body.SpanStart)}>(value)";
            diagnostic.Guide(string.Format(LeafOutcomeAnalyzer_DroppedResult_Explicit, success));
        }
        context.ReportDiagnostic(diagnostic.BuildDiagnostic());

        bool IsResult(ITypeSymbol? type)
        {
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            {
                type = nullable.TypeArguments[0];
            }
            return type.IsDefinition(symbols.Result)
                || type.IsDefinition(symbols.Failure)
                || stepResult is not null
                    && type is INamedTypeSymbol named
                    && (
                        SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, stepResult)
                        || named.AllInterfaces.Any(item =>
                            SymbolEqualityComparer.Default.Equals(item.OriginalDefinition, stepResult)
                        ));
        }

        bool ErasesResult(ExpressionSyntax outcome)
        {
            // An arm can first become a Foam Result, then be boxed by its containing expression.
            foreach (
                var expression in outcome.AncestorsAndSelf().TakeWhile(node => node != body).OfType<ExpressionSyntax>())
            {
                var conversion = model.GetConversion(expression, token);
                // Both user-defined and union conversions expose the method that converts the value.
                if (conversion is { IsMethodGroup: false, MethodSymbol: not null }
                    && !IsResult(model.GetTypeInfo(expression, token).ConvertedType))
                {
                    return false;
                }
                if (conversion.IsBoxing
                    || conversion.IsReference
                    || expression != outcome && expression is CastExpressionSyntax cast && reader.IsWideningCast(cast))
                {
                    return true;
                }
            }
            return false;
        }

        bool IsExplicitOutcome(ExpressionSyntax outcome)
            => outcome is InvocationExpressionSyntax call
            && model.GetSymbolInfo(call, token).Symbol is IMethodSymbol target
            && target.ContainingType.IsDefinition(symbols.Flow)
            && (
                target.Name == "Error" && SymbolExtensions.IsConcreteErrorType(target.TypeArguments[0])
                || target.Name == "Ok"
                    && model.GetTypeInfo(outcome, token).Type is INamedTypeSymbol { TypeArguments.Length: 1 } type
                    && SymbolEqualityComparer.Default.Equals(type.TypeArguments[0], value));
    }

    private static INamedTypeSymbol ResultTypeFor(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax dropped,
        ITypeSymbol droppedType,
        ITypeSymbol returnType,
        ITypeSymbol value,
        KnownTypeSymbols symbols)
    {
        var result = symbols
            .Result.First(type =>
                SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, symbols.StepMarker!.ContainingAssembly)
            )
            .Construct([value], [value.NullableAnnotation]);
        var task = ExecutionMethod.TaskKind(returnType);
        if (task == ExecutionMethodKind.Sync)
        {
            task = ExecutionMethod.TaskKind(droppedType);
        }
        if (task == ExecutionMethodKind.Sync)
        {
            task = dropped
                .Ancestors()
                .TakeWhile(node => node is not (MethodDeclarationSyntax or LambdaExpressionSyntax))
                .OfType<InvocationExpressionSyntax>()
                .Where(call => SymbolExtensions.NameOf(call.Expression) == "FromResult")
                .Select(call =>
                    context.SemanticModel.GetTypeInfo(call, context.CancellationToken).Type is { } type
                        ? ExecutionMethod.TaskKind(type)
                        : ExecutionMethodKind.Sync
                )
                .FirstOrDefault(kind => kind != ExecutionMethodKind.Sync);
        }
        return task == ExecutionMethodKind.Sync
            ? result
            : context
                .SemanticModel.Compilation.GetTypeByMetadataName($"System.Threading.Tasks.{task}`1")!
                .Construct(result);
    }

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
