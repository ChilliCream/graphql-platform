using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks final operation, factory, answer, condition, value and per-site error bindings against the plan.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FactoryBindingAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        Errors.UnexpectedOperation,
        Errors.UnknownErrorType,
        Errors.UnknownStep,
        Errors.IndirectStepValue,
        Errors.PrivateMethodUsage
    ];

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
        if ((StepExecution.FindMethod(context, marker) ?? StepExecution.FindPrivateComposition(context, symbols))
            is not { } method)
        {
            return;
        }

        var syntax = (MethodDeclarationSyntax)context.Node;
        if (StepExecution.IsComposition(context, method, symbols))
        {
            CheckComposition(context, syntax, symbols, marker, method.ContainingType);
        }
        else if (StepExecution.FindLeafContract(method, symbols) is { } contract)
        {
            CheckLeafBindings(context, syntax, contract, symbols);
        }
    }

    private static void CheckLeafBindings(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        AttributeData contract,
        KnownTypeSymbols symbols)
    {
        var errors = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var canCompare = true;
        foreach (var outcome in BoundLeafOutcomes.Read(context, contract, symbols))
        {
            switch (outcome.Kind)
            {
                case BoundLeafOutcomes.OutcomeKind.Valid:
                    if (outcome.Method is { Name: "Error" } method)
                    {
                        errors.Add(method.TypeArguments[0]);
                    }
                    break;
                case BoundLeafOutcomes.OutcomeKind.Foreign:
                    if (outcome is { Expression: InvocationExpressionSyntax call, Method: { } target })
                    {
                        ReportUnexpected(
                            context,
                            call.Expression.GetLocation(),
                            call.ToString(),
                            target.ToDisplayString(),
                            $"Foam.Flow.{target.Name}");
                    }
                    canCompare = false;
                    break;
                case BoundLeafOutcomes.OutcomeKind.NonConcreteError:
                    var authored = outcome.Expression is InvocationExpressionSyntax error
                        ? SymbolExtensions.FindFailureType(outcome.Site.Model, error, context.CancellationToken)
                        : null;
                    context.ReportDiagnostic(
                        ErrorTypeDiagnostic
                            .At(
                                outcome.Expression.GetLocation(),
                                StepName(context),
                                outcome.Expression.ToString(),
                                (authored ?? outcome.Method?.TypeArguments[0])?.ToDisplayString(),
                                ExpectedErrors())
                            .BuildDiagnostic());
                    canCompare = false;
                    break;
                default:
                    canCompare = false;
                    break;
            }
        }
        if (canCompare && !MatchesRuntimeErrors(errors, contract.ConstructorArguments[0]))
        {
            context.ReportDiagnostic(
                ErrorTypeDiagnostic
                    .At(
                        syntax.Identifier.GetLocation(),
                        StepName(context),
                        syntax.Identifier.Text,
                        ErrorNames(errors),
                        ExpectedErrors())
                    .Guide(FactoryBindingAnalyzer_CheckLeafBindings_Guide)
                    .BuildDiagnostic());
        }

        string ExpectedErrors()
            => ErrorNames(
                contract.ConstructorArguments[0].Values.Select(static item => item.Value).OfType<ITypeSymbol>());
    }

    private static string ErrorNames(IEnumerable<ITypeSymbol> errors)
    {
        var names = string.Join(
            ", ",
            errors.Select(static item => item.ToDisplayString()).OrderBy(static item => item, StringComparer.Ordinal));
        return names.Length == 0 ? FactoryBindingAnalyzer_ErrorNames_None : names;
    }

    private static string StepName(SyntaxNodeAnalysisContext context)
        => ((IMethodSymbol)context.ContainingSymbol!).ContainingType.TypeName();

    private static void ReportUnexpected(
        SyntaxNodeAnalysisContext context,
        Location location,
        string call,
        string actual,
        string expected)
        => ReportMismatch(
            context,
            location,
            call,
            string.Format(FactoryBindingAnalyzer_ReportUnexpected_Found, actual, expected),
            FactoryBindingAnalyzer_ReportUnexpected_Guide);

    private static void ReportMismatch(
        SyntaxNodeAnalysisContext context,
        Location location,
        string call,
        string found,
        string guide)
    {
        var quoted = DiagnosticSource.Quote(call);
        context.ReportDiagnostic(
            FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .Step(StepName(context))
                .What(string.Format(FactoryBindingAnalyzer_ReportMismatch_What, quoted, StepName(context)))
                .Found(found)
                .Guide(guide)
                .BuildDiagnostic());
    }

    private static bool MatchesRuntimeErrors(HashSet<ITypeSymbol> errors, TypedConstant emittedErrors)
    {
        var emitted = emittedErrors.Values.Select(static tag => tag.Value).OfType<ITypeSymbol>();
        if (errors.SetEquals(emitted))
        {
            return true;
        }

        // Roslyn can distinguish different annotations on the same CLR tag.
        var tags = emitted.ToArray();
        return errors.All(error => tags.Any(tag => SymbolExtensions.HaveSameRuntimeErrorType(error, tag)))
            && tags.All(tag => errors.Any(error => SymbolExtensions.HaveSameRuntimeErrorType(tag, error)));
    }

    private static void CheckComposition(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        KnownTypeSymbols symbols,
        INamedTypeSymbol marker,
        INamedTypeSymbol owner)
    {
        if (!OperationBinding.CanReadMember(context.SemanticModel, syntax, context.CancellationToken))
        {
            return;
        }

        var foam = marker.ContainingAssembly;
        var factories = new CompositionFactoryCheck(
            context.SemanticModel,
            syntax,
            owner,
            symbols,
            context.CancellationToken);
        var errors = new CompositionErrorCheck(
            context.SemanticModel,
            syntax,
            owner,
            factories.PlanTree,
            symbols,
            context.CancellationToken);
        var checks = new BindingChecks(marker, factories, errors, symbols);
        var diagnostics = new List<Diagnostic>();
        if (syntax.Identifier.ValueText == "Execute")
        {
            diagnostics.AddRange(errors.CheckResultOutcomes(syntax));
            ReportErrorBindings(context, diagnostics);
        }
        CheckPlanConversions(context, syntax, symbols, factories);
        CheckValues(context, syntax, owner, factories, symbols);
        var changedConditions = CheckAnswers(context, syntax, symbols, owner, factories);
        CheckConditions(context, syntax, factories, changedConditions);
        HashSet<int>? selectedSteps = null;
        foreach (var node in syntax.DescendantNodes())
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case SelectClauseSyntax select when !factories.HasBranchHint(select.Expression):
                    CheckQueryMethod(
                        context,
                        select.SelectKeyword,
                        context.SemanticModel.GetSymbolInfo(select, context.CancellationToken),
                        foam,
                        symbols);
                    if (factories.PlanTree is { } plan)
                    {
                        selectedSteps ??= SelectedStepSites.Read(factories.PlanOwner, plan);
                        CheckSelection(
                            context,
                            select,
                            selectedSteps.Contains(select.SpanStart - syntax.SpanStart),
                            factories,
                            symbols);
                    }
                    break;
                case QueryClauseSyntax clause when !factories.HasBranchHint(clause):
                    var queryInfo = context.SemanticModel.GetQueryClauseInfo(clause, context.CancellationToken);
                    var keyword = clause.GetFirstToken();
                    CheckQueryMethod(context, keyword, queryInfo.OperationInfo, foam, symbols);
                    if (clause is FromClauseSyntax { Type: not null })
                    {
                        CheckQueryMethod(context, keyword, queryInfo.CastInfo, foam, symbols);
                    }
                    break;
                case InvocationExpressionSyntax call when !factories.HasBranchHint(call):
                    if (errors.CheckResultCall(call, diagnostics))
                    {
                        ReportErrorBindings(context, diagnostics);
                    }
                    else if (!CheckFactory(context, call, factories))
                    {
                        CheckInvocation(context, call, checks, diagnostics);
                    }
                    break;
            }
        }
    }

    private static void CheckPlanConversions(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        KnownTypeSymbols symbols,
        CompositionFactoryCheck factories)
    {
        foreach (
            var (site, conversion) in ReadAuthoredPlanConversions(
                context.SemanticModel,
                syntax,
                symbols,
                positions: null,
                context.CancellationToken))
        {
            if (!factories.HasBranchHint(site))
            {
                context.ReportDiagnostic(
                    FoamDiagnosticBuilder
                        .Create(Errors.UnexpectedOperation, site.GetLocation())
                        .Step(StepName(context))
                        .What(
                            string.Format(
                                FactoryBindingAnalyzer_CheckPlanConversions_What,
                                site,
                                conversion.ToDisplayString()))
                        .Found(FactoryBindingAnalyzer_CheckPlanConversions_Found)
                        .Guide(FactoryBindingAnalyzer_CheckPlanConversions_Guide)
                        .BuildDiagnostic());
            }
        }
    }

    internal static IEnumerable<(ExpressionSyntax Site, IMethodSymbol Conversion)> ReadAuthoredPlanConversions(
        SemanticModel model,
        MethodDeclarationSyntax syntax,
        KnownTypeSymbols symbols,
        PlanPositionCheck? positions,
        CancellationToken cancellationToken)
    {
        if (symbols.StepMarker is not { } marker
            || OperationBinding.Read(model, syntax, cancellationToken) is not { } body)
        {
            yield break;
        }

        foreach (var operation in body.Descendants())
        {
            if (operation is IConversionOperation { OperatorMethod: { } conversion, Syntax: ExpressionSyntax site }
                && !CompositionOperations.IsFramework(conversion, marker)
                && (
                    CompositionOperations.IsComputation(conversion.ReturnType, symbols)
                    || conversion.ReturnType.IsDefinition(symbols.Failure))
                && !CompositionOperations.IsGeneratedResultConversion(conversion, symbols)
                && (positions ??= new(model, syntax, symbols, cancellationToken)).Contains(site))
            {
                yield return (site, conversion);
            }
        }
    }

    private static void CheckSelection(
        SyntaxNodeAnalysisContext context,
        SelectClauseSyntax select,
        bool planned,
        CompositionFactoryCheck factories,
        KnownTypeSymbols symbols)
    {
        var runsStep = CompositionOperations.RunsSelectedStep(
            context.SemanticModel,
            select,
            symbols,
            context.CancellationToken);
        if (planned == runsStep
            || factories.HasCompilerErrorBefore(select)
            || runsStep && factories.HasCopiedQuery(select))
        {
            return;
        }

        var expression = select.Expression;
        if (planned)
        {
            ReportMismatch(
                context,
                expression.GetLocation(),
                expression.ToString(),
                FactoryBindingAnalyzer_CheckSelection_NotExecuted,
                FactoryBindingAnalyzer_CheckSelection_Guide);
            return;
        }

        var step = StepName(context);
        context.ReportDiagnostic(
            FoamDiagnosticBuilder
                .Create(Errors.IndirectStepValue, expression.GetLocation())
                .Step(step)
                .What(
                    string.Format(FactoryBindingAnalyzer_CheckSelection_What, step, DiagnosticSource.Quote(expression)))
                .Found(FactoryBindingAnalyzer_CheckSelection_NotInPlan)
                .Guide(FactoryBindingAnalyzer_CheckSelection_Guide)
                .BuildDiagnostic());
    }

    // The plan took the proof from the method that C# selected before the generated code existed. Returns the
    // conditions that it reports.
    private static HashSet<SyntaxNode> CheckAnswers(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        KnownTypeSymbols symbols,
        INamedTypeSymbol owner,
        CompositionFactoryCheck factories)
    {
        var counted = CountedAnswerInfo.Read(factories.PlanOwner, factories.PlanTree).ToArray();
        var changed = new HashSet<SyntaxNode>();
        var tests = counted.Select(static answer => answer.Test).Where(static test => test.Length > 0).Distinct();
        foreach (var test in tests)
        {
            if (Find(test) is { } answer
                && FindForeignOperator(context, answer) is var (condition, sign, type)
                && !factories.HasCompilerErrorBefore(condition)
                && !factories.HasChangedValueBefore(condition)
                && changed.Add(condition))
            {
                ReportMismatch(
                    context,
                    condition.GetLocation(),
                    condition.ToString(),
                    string.Format(
                        FactoryBindingAnalyzer_CheckAnswers_FoundOperator,
                        sign,
                        type?.ToDisplayString() ?? FactoryBindingAnalyzer_CheckAnswers_UnknownType,
                        answer),
                    RecommendBool(context.Compilation, type));
            }
        }
        var values = new ValueExpressionInspector(
            context.SemanticModel,
            symbols,
            syntax.SpanStart,
            static _ => false,
            context.CancellationToken);
        foreach (
            var answers in counted
                .Select(static answer => answer.Call)
                .OfType<AnswerCallInfo>()
                .GroupBy(static call => call.Call))
        {
            if (Find(answers.Key) is not InvocationExpressionSyntax call)
            {
                continue;
            }

            var bound =
                OperationBinding.Read(context.SemanticModel, call, context.CancellationToken) as IInvocationOperation;
            var proofs = bound is null
                ? []
                : AnswerProofInspector
                    .ReadCall(
                        bound,
                        symbols,
                        context.Compilation,
                        owner,
                        readOpenWitnesses: syntax.TypeParameterList is not null)
                    .ToArray();
            var lost = answers.FirstOrDefault(answer =>
                !proofs.Any(proof => proof.Fact == answer.Fact && IsSameValue(proof.Value, Find(answer.Value)))
            );
            if (lost is null
                || factories.HasCompilerErrorBefore(call)
                || factories.HasChangedValueBefore(call))
            {
                continue;
            }

            var selected = bound is null
                ? FactoryBindingAnalyzer_CheckAnswers_NoOperation
                : (bound.TargetMethod.ReducedFrom ?? bound.TargetMethod).ToDisplayString();
            var value = syntax.SyntaxTree.GetText(context.CancellationToken).ToString(Locate(lost.Value));
            ReportMismatch(
                context,
                call.Expression.GetLocation(),
                call.ToString(),
                string.Format(
                    FactoryBindingAnalyzer_CheckAnswers_FoundProofLost,
                    selected,
                    PlanAnalysisState.DisplayType(lost.Fact),
                    value),
                FactoryBindingAnalyzer_CheckAnswers_GuideProofLost);
        }
        return changed;

        // The final method can prove the fact on another argument that passes the same variable.
        bool IsSameValue(SyntaxNode passed, SyntaxNode? value)
        {
            var expression = passed is ArgumentSyntax argument ? argument.Expression : passed as ExpressionSyntax;
            while (
                expression is not null && ValueExpressionInspector.UnwrapRead(expression) is CastExpressionSyntax cast
            )
            {
                expression = cast.Expression;
            }
            return expression is not null
                && value is ExpressionSyntax counted
                && values.FindReference(counted) is { } reference
                && values.FindReference(expression) == reference;
        }

        TextSpan Locate(TextSpan span) => new(syntax.SpanStart + span.Start, span.Length);

        // An editor can still have the plan of an older text.
        SyntaxNode? Find(TextSpan span)
            => syntax.Span.Contains(Locate(span)) ? syntax.FindNode(Locate(span), getInnermostNodeForTie: true) : null;
    }

    // Finds the first operator between an answer and its condition that is not the one of 'bool'. Another type can give
    // '&&', '||' and '!' any meaning.
    private static (ExpressionSyntax Condition, string Sign, ITypeSymbol? Type)? FindForeignOperator(
        SyntaxNodeAnalysisContext context,
        SyntaxNode answer)
    {
        for (var node = answer.Parent; ; node = node.Parent)
        {
            SyntaxToken sign;
            switch (node)
            {
                case ParenthesizedExpressionSyntax:
                    continue;
                case PrefixUnaryExpressionSyntax not when not.IsKind(SyntaxKind.LogicalNotExpression):
                    sign = not.OperatorToken;
                    break;
                case BinaryExpressionSyntax both
                    when both.IsKind(SyntaxKind.LogicalAndExpression) || both.IsKind(SyntaxKind.LogicalOrExpression):
                    sign = both.OperatorToken;
                    break;
                default:
                    return null;
            }

            var operation = OperationBinding.Read(context.SemanticModel, node, context.CancellationToken);
            var method = operation switch
            {
                IUnaryOperation unary => unary.OperatorMethod,
                IBinaryOperation binary => binary.OperatorMethod,
                _ => null
            };
            if (method is not null
                || operation?.Type?.SpecialType != SpecialType.System_Boolean)
            {
                // An extension block declares its operators for the type of its parameter.
                var type = method?.ContainingType is { ExtensionParameter.Type: { } extended }
                    ? extended
                    : method?.ContainingType ?? operation?.Type;
                return ((ExpressionSyntax)node, sign.Text, type);
            }
        }
    }

    private static void CheckConditions(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        CompositionFactoryCheck factories,
        HashSet<SyntaxNode> reported)
    {
        foreach (
            var (condition, type) in CompositionConditionCheck.FindRejected(
                context.SemanticModel,
                syntax,
                factories.PlanTree,
                context.CancellationToken))
        {
            if (!reported.Any(node => condition.Span.Contains(node.Span))
                && !factories.HasCompilerErrorBefore(condition)
                && !factories.HasChangedValueBefore(condition))
            {
                ReportMismatch(
                    context,
                    condition.GetLocation(),
                    condition.ToString(),
                    string.Format(FactoryBindingAnalyzer_CheckConditions_Found, type.ToDisplayString()),
                    RecommendBool(context.Compilation, type));
            }
        }
    }

    // C# also tests a type that has only the operator true.
    private static string RecommendBool(Compilation compilation, ITypeSymbol? type)
        => type is null
        || compilation.ClassifyConversion(type, compilation.GetSpecialType(SpecialType.System_Boolean)).Exists
            ? FactoryBindingAnalyzer_RecommendBool_GuideCast
            : string.Format(FactoryBindingAnalyzer_RecommendBool_GuideTest, type.ToDisplayString());

    private static void CheckValues(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        INamedTypeSymbol owner,
        CompositionFactoryCheck factories,
        KnownTypeSymbols symbols)
    {
        foreach (
            var (value, type, planType) in CompositionValueCheck.FindChanged(
                context.SemanticModel,
                syntax,
                owner,
                factories.PlanTree,
                context.CancellationToken))
        {
            if (factories.HasCompilerErrorBefore(value)
                || factories.HasBranchHint(value)
                || value is ExpressionSyntax projection
                    && CompositionOperations.ReadMapStepProjection(
                        context.SemanticModel,
                        projection,
                        symbols,
                        context.CancellationToken)
                        is not null)
            {
                continue;
            }

            if (type.IsRefLikeType)
            {
                context.ReportDiagnostic(
                    FoamDiagnosticBuilder
                        .Create(Errors.UnexpectedOperation, value.GetLocation())
                        .Step(StepName(context))
                        .What(string.Format(FactoryBindingAnalyzer_CheckValues_What, StepName(context), value))
                        .Found(string.Format(FactoryBindingAnalyzer_CheckValues_Found, value, type.ToDisplayString()))
                        .Guide(FactoryBindingAnalyzer_CheckValues_Guide)
                        .BuildDiagnostic());
                continue;
            }

            factories.AddChangedValue(value);
            var isVariable = value is SingleVariableDesignationSyntax;
            // C# annotates the type of a variable that 'var' declares, and a pattern cannot declare that annotation.
            var typeName = type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
            var planTypeName = planType.ToDisplayString();
            ReportMismatch(
                context,
                value.GetLocation(),
                value.ToString(),
                string.Format(
                    isVariable
                        ? FactoryBindingAnalyzer_CheckValues_FoundChangedVariable
                        : FactoryBindingAnalyzer_CheckValues_FoundChangedValue,
                    typeName,
                    planTypeName),
                isVariable
                    ? RecommendVariableCast(type, typeName, planTypeName)
                    : RecommendValueCast(context.Compilation, type, planType));
        }
    }

    // A pattern cannot declare a variable as 'dynamic'.
    private static string RecommendVariableCast(ITypeSymbol type, string typeName, string planTypeName)
        => type.TypeKind == TypeKind.Dynamic
            ? string.Format(FactoryBindingAnalyzer_RecommendVariableCast_GuideStaticCast, planTypeName)
            : string.Format(FactoryBindingAnalyzer_RecommendVariableCast_GuideVariableCast, typeName, typeName);

    private static string RecommendValueCast(Compilation compilation, ITypeSymbol type, ITypeSymbol planType)
    {
        // A plan cannot pass a 'dynamic' value on.
        if (type.TypeKind == TypeKind.Dynamic)
        {
            return string.Format(FactoryBindingAnalyzer_RecommendValueCast_GuideStaticCast, planType.ToDisplayString());
        }

        var conversion = compilation.ClassifyConversion(type, planType);
        if (!conversion.Exists
            && planType.SpecialType == SpecialType.System_Boolean
            && IsTestable(type))
        {
            return RecommendBool(compilation, type);
        }

        // C# also allows a cast between reference types that fails at run time.
        return conversion.Exists && (conversion.IsImplicit || !conversion.IsReference)
            ? string.Format(
                FactoryBindingAnalyzer_RecommendValueCast_GuideKeepType,
                type.ToDisplayString(),
                planType.ToDisplayString())
            : string.Format(FactoryBindingAnalyzer_RecommendValueCast_GuideCastOperand, type.ToDisplayString());

        static bool IsTestable(ITypeSymbol type)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                if (!current.GetMembers(WellKnownMemberNames.TrueOperatorName).IsEmpty)
                {
                    return true;
                }
            }
            return false;
        }
    }

    private static void ReportErrorBindings(SyntaxNodeAnalysisContext context, List<Diagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            context.ReportDiagnostic(diagnostic);
        }
        diagnostics.Clear();
    }

    private static bool CheckFactory(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        CompositionFactoryCheck factories)
    {
        if (!factories.HasMismatch(expression))
        {
            return false;
        }
        if (factories.HasChangedValueBefore(expression))
        {
            return true;
        }

        var target = expression is InvocationExpressionSyntax call ? call.Expression : expression;
        var actual = context.SemanticModel.GetSymbolInfo(expression, context.CancellationToken).Symbol;
        if (actual is null && factories.HasCompilerErrorBefore(expression))
        {
            // The C# error is enough, unless a step that fits is only out of sight.
            if (expression is InvocationExpressionSyntax rejected
                && UnknownStepSuggestions
                    .For(
                        context.Compilation,
                        KnownTypeSymbols.GetOrCreate(context.Compilation),
                        context.CancellationToken)
                    .FindImport(
                        context.SemanticModel,
                        rejected,
                        ((IMethodSymbol)context.ContainingSymbol!).ContainingType,
                        context.CancellationToken)
                    is { } diagnostic)
            {
                context.ReportDiagnostic(diagnostic.BuildDiagnostic());
            }
            return true;
        }

        if (actual is IMethodSymbol selected
            && expression is InvocationExpressionSyntax invocation)
        {
            var symbols = KnownTypeSymbols.GetOrCreate(context.Compilation);
            if (CompositionOperations.IsFactory(selected, symbols)
                && OperationBinding.Read(context.SemanticModel, invocation, context.CancellationToken)
                    is IInvocationOperation bound
                && bound.Arguments.Any(argument =>
                    argument.Parameter?.Type.IsDefinition(symbols.Result) == true
                    && argument.Value is IConversionOperation conversion
                    && CompositionOperations.IsGeneratedResultConversion(conversion.OperatorMethod, symbols)
                ))
            {
                // The step cannot run in a value argument. FOAM205 points to the conversion itself.
                return true;
            }
        }

        var expected = factories.ExpectedTarget(expression);
        var actualName = actual?.ToDisplayString() ?? FactoryBindingAnalyzer_CheckFactory_NoOperation;
        var expectedName = expected?.ToDisplayString() ?? FactoryBindingAnalyzer_CheckFactory_UnverifiedConstruction;
        if (actual is not null
            && expected is not null
            && actualName == expectedName
            && FindExpectedFactory(context.Compilation, expected) is { } factory)
        {
            var format = SymbolDisplayFormat
                .FullyQualifiedFormat.WithMemberOptions(
                    SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeParameters)
                .WithParameterOptions(
                    SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeParamsRefOut);
            actualName = actual.ToDisplayString(format);
            ReportMismatch(
                context,
                target.GetLocation(),
                expression.ToString(),
                string.Format(
                    actual is ITypeSymbol
                        ? FactoryBindingAnalyzer_CheckFactory_FoundSelectedType
                        : FactoryBindingAnalyzer_CheckFactory_FoundSelectedSymbol,
                    actualName,
                    factory.ToDisplayString(format)),
                FactoryBindingAnalyzer_ReportUnexpected_Guide);
        }
        else if (expression is InvocationExpressionSyntax { ArgumentList.Arguments.Count: > 0 } planned
            && actual is IMethodSymbol { ReducedFrom: null } other
            && expected is not null
            && other.Name == expected.Name
            && !SymbolEqualityComparer.Default.Equals(other.ReturnType.OriginalDefinition, expected.OriginalDefinition)
            && CompositionFactoryCheck.IsFactory(
                other,
                context.Compilation,
                KnownTypeSymbols.GetOrCreate(context.Compilation)))
        {
            ReportMismatch(
                context,
                target.GetLocation(),
                expression.ToString(),
                string.Format(FactoryBindingAnalyzer_CheckFactory_FoundMismatch, actualName, expectedName),
                RecommendCast(planned, other, FindExpectedFactory(context.Compilation, expected)));
        }
        else
        {
            ReportUnexpected(context, target.GetLocation(), expression.ToString(), actualName, expectedName);
        }

        return true;
    }

    // Foam chose before it could see the type of an argument, so C# found another step that fits better.
    private static string RecommendCast(InvocationExpressionSyntax call, IMethodSymbol selected, IMethodSymbol? planned)
    {
        var changed = call
            .ArgumentList.Arguments.Where(
                (argument, index) =>
                    planned is not null
                    && !SymbolEqualityComparer.Default.Equals(
                        FindParameterType(selected, argument, index),
                        FindParameterType(planned, argument, index)))
            .ToArray();
        return changed.Length == 1
            ? string.Format(FactoryBindingAnalyzer_RecommendCast_GuideSingle, changed[0].Expression)
            : FactoryBindingAnalyzer_RecommendCast_GuideMultiple;
    }

    private static ITypeSymbol? FindParameterType(IMethodSymbol method, ArgumentSyntax argument, int index)
        => argument.NameColon is { Name.Identifier.ValueText: var name }
            ? method.Parameters.FirstOrDefault(parameter => parameter.Name == name)?.Type
            : method.Parameters.ElementAtOrDefault(index)?.Type;

    private static IMethodSymbol? FindExpectedFactory(Compilation compilation, ITypeSymbol expected)
    {
        if (expected is not INamedTypeSymbol step)
        {
            return null;
        }

        // The witness records the result type. Name a factory only when that type identifies one.
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        if (!step.HasAttribute(symbols.StepAttribute) || step.GetStepGroup() is not { } group)
        {
            return null;
        }

        IMethodSymbol? match = null;
        foreach (var container in step.ContainingNamespace.GetTypeMembers(group.FactoryClass, 0))
        {
            var members = container.GetTypeMembers()
                .Where(static type => type.IsExtension)
                .SelectMany(type => type.GetMembers(step.Name));
            foreach (var member in members)
            {
                if (member is not IMethodSymbol method
                    || method.Arity != step.Arity
                    || !CompositionFactoryCheck.IsFactory(method, compilation, symbols))
                {
                    continue;
                }

                var candidate = method.Arity == 0 ? method : method.Construct(step.TypeArguments.ToArray());
                if (SymbolEqualityComparer.Default.Equals(candidate.ReturnType, step))
                {
                    if (match is not null)
                    {
                        return null;
                    }

                    match = candidate;
                }
            }
        }

        return match;
    }

    private static void CheckInvocation(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        BindingChecks checks,
        List<Diagnostic> diagnostics)
    {
        var (marker, factories, errors, symbols) = checks;
        var method = context.SemanticModel.GetSymbolInfo(call, context.CancellationToken).Symbol as IMethodSymbol;
        errors.CheckInvocation(call, method, marker.ContainingAssembly, diagnostics);
        ReportErrorBindings(context, diagnostics);
        if (method is null
            || factories.HasReportedBindingError(call)
            || factories.BindsPrivateComposition(call, method)
            || CompositionOperations.IsHiddenExecution(context, call, method, marker, symbols))
        {
            return;
        }
        var owner = ((IMethodSymbol)context.ContainingSymbol!).ContainingType;
        switch (
            CompositionOperations.ReadResultProjection(
                context.SemanticModel,
                call,
                method,
                owner,
                symbols,
                context.CancellationToken)
        )
        {
            case "let":
                context.ReportDiagnostic(
                    FoamDiagnosticBuilder
                        .Create(Errors.IndirectStepValue, call.GetLocation())
                        .Step(owner.TypeName())
                        .What(string.Format(FactoryBindingAnalyzer_CheckInvocation_ResultInLet, call, owner))
                        .Guide(StepUsageAnalyzer_CheckProjection_ResultGuide)
                        .BuildDiagnostic());
                return;
            case "Map":
                return;
        }

        var name = method.Name;
        var isPrivateResult = PrivateResultMethods.IsCandidate(method, owner, symbols);
        var isPrivatePlan = PrivateMethodDiagnostics.IsPrivateStepMethod(method, owner, symbols);
        if ((
                isPrivateResult
                || isPrivatePlan
                || StepExecution.IsPrivateComposition(
                    method,
                    symbols,
                    context.CancellationToken,
                    includeRejected: true))
            && !new PlanPositionCheck(context.SemanticModel, context.Node, symbols, context.CancellationToken).Contains(
                call))
        {
            // Step usage checks private calls in data positions, even when lowering rejects the plan.
            return;
        }
        if (CompositionOperations.IsComputation(method.ReturnType, symbols)
            && !CompositionOperations.IsAssumption(method, symbols, context.CancellationToken)
            && CompositionOperations.ReadMapStepProjection(
                context.SemanticModel,
                call,
                symbols,
                context.CancellationToken)
                is not null)
        {
            // Step usage reports the projected step rather than an unexpected call at the same site.
            return;
        }
        if (isPrivateResult
                ? factories.PlanTree is not null
                : CompositionOperations.IsUnexpectedInvocation(context, call, method, marker, symbols))
        {
            if (CompositionOperations.IsAssumption(method, symbols, context.CancellationToken))
            {
                var quoted = DiagnosticSource.Quote(call);
                var suffix =
                    call.Expression is MemberAccessExpressionSyntax access
                    && (!method.IsStatic || method.ReducedFrom is not null)
                        ? $".{access.Name}{DiagnosticSource.Quote(call.ArgumentList)}"
                        : quoted;
                context.ReportDiagnostic(
                    FoamDiagnosticBuilder
                        .Create(Errors.UnexpectedOperation, call.Expression.GetLocation())
                        .Step(StepName(context))
                        .What(string.Format(FactoryBindingAnalyzer_CheckInvocation_What, quoted, StepName(context)))
                        .Found(FactoryBindingAnalyzer_CheckInvocation_Found)
                        .Guide(string.Format(FactoryBindingAnalyzer_CheckInvocation_Guide, suffix))
                        .BuildDiagnostic());
                return;
            }

            ReportUnexpected(
                context,
                call.Expression.GetLocation(),
                call.ToString(),
                method.ToDisplayString(),
                FindHiddenStep(context, call.Expression, symbols)
                    ?? string.Format(FactoryBindingAnalyzer_CheckInvocation_ExpectedOperation, name));
            return;
        }
        if (CompositionOperations.IsFactory(method, symbols) || !CompositionOperations.IsFramework(method, marker))
        {
            return;
        }
        var args = call.ArgumentList.Arguments;
        if (CompositionOperationTable.Has(name, CompositionOperationFlags.Continuation)
            && args.Count == 1)
        {
            CheckMethodGroup(context, args[0].Expression, factories, symbols);
        }
    }

    private static void CheckQueryMethod(
        SyntaxNodeAnalysisContext context,
        SyntaxToken keyword,
        SymbolInfo info,
        IAssemblySymbol foam,
        KnownTypeSymbols symbols)
    {
        if (info.Symbol is IMethodSymbol method
            && !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, foam)
            && (
                CompositionOperations.IsComputation(method.ReceiverType, symbols)
                || CompositionOperations.IsComputation(method.ReturnType, symbols)))
        {
            ReportUnexpected(
                context,
                keyword.GetLocation(),
                keyword.Parent?.ToString() ?? keyword.Text,
                method.ToDisplayString(),
                string.Format(FactoryBindingAnalyzer_CheckQueryMethod_ExpectedOperation, method.Name));
        }
    }

    private static void CheckMethodGroup(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        CompositionFactoryCheck factories,
        KnownTypeSymbols symbols)
    {
        expression = SymbolExtensions.Unwrap(expression);
        if (expression is not (SimpleNameSyntax or MemberAccessExpressionSyntax)
            || factories.HasReportedBindingError(expression)
            || CheckFactory(context, expression, factories))
        {
            return;
        }

        var method = context.SemanticModel.GetSymbolInfo(expression, context.CancellationToken).Symbol as IMethodSymbol;
        if (method is not null
            && !factories.BindsPrivateComposition(expression, method)
            && !CompositionFactoryCheck.IsFactory(method, context.Compilation, symbols)
            && CompositionOperations.IsComputation(method.ReturnType, symbols))
        {
            ReportUnexpected(
                context,
                expression.GetLocation(),
                expression.ToString(),
                method.ToDisplayString(),
                FindHiddenStep(context, expression, symbols)
                    ?? string.Format(FactoryBindingAnalyzer_CheckMethodGroup_ExpectedFactory, method.Name));
        }
    }

    // A rejected composition has no plan that names the step, but its factory is still imported under the written name.
    private static string? FindHiddenStep(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax target,
        KnownTypeSymbols symbols)
        => target is SimpleNameSyntax { Identifier.ValueText: var name }
            ? context
                .SemanticModel.GetImportScopes(target.SpanStart, context.CancellationToken)
                .SelectMany(static scope => scope.Imports)
                .Select(static import => import.NamespaceOrType)
                .OfType<INamedTypeSymbol>()
                .SelectMany(type => type.GetMembers(name))
                .OfType<IMethodSymbol>()
                .FirstOrDefault(method => CompositionFactoryCheck.IsFactory(method, context.Compilation, symbols))
                ?.ReturnType.ToDisplayString()
            : null;

    private readonly record struct BindingChecks(
        INamedTypeSymbol Marker,
        CompositionFactoryCheck Factories,
        CompositionErrorCheck Errors,
        KnownTypeSymbols Symbols);
}
