using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks execution declarations, unexecuted work, direct execution, discarded values and hidden names in steps,
/// methods outside steps that call themselves instead of a factory, and proofs outside steps that have no effect.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StepUsageAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        Errors.UnexecutedStep,
        Errors.HiddenStepExecution,
        Errors.DiscardedSuccessfulValue,
        Errors.NonPrivateExecute,
        Errors.StepFromMapError,
        Errors.ErrorFromOrElse,
        Errors.ErrorSwitchWithoutCatchAll,
        Errors.StepsThatNeverRun,
        Errors.InvalidMaxDegreeOfParallelism,
        Errors.ReservedStepMember,
        Errors.SelfCallingMethod,
        Errors.ProofWithoutAnswer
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
            start.RegisterSyntaxNodeAction(
                context => HandlerRules.Analyze(context, symbols),
                SyntaxKind.InvocationExpression);
            if (symbols.StepMarker is { } marker)
            {
                start.RegisterSyntaxNodeAction(
                    context => AnalyzeMethod(context, symbols, marker),
                    SyntaxKind.MethodDeclaration);
                start.RegisterSyntaxNodeAction(
                    context => HiddenErrorType.Analyze(context, symbols, marker),
                    SyntaxKind.RecordDeclaration,
                    SyntaxKind.RecordStructDeclaration);
                start.RegisterSyntaxNodeAction(
                    context => SelfCallingMethod.Analyze(context, symbols),
                    SyntaxKind.MethodDeclaration);
                start.RegisterSyntaxNodeAction(
                    context => MisplacedProof.Analyze(context, symbols),
                    SyntaxKind.Attribute);
            }
        });
    }

    private static void AnalyzeMethod(
        SyntaxNodeAnalysisContext context,
        KnownTypeSymbols symbols,
        INamedTypeSymbol marker)
    {
        if (StepExecution.FindMethod(context, marker) is not { } method)
        {
            return;
        }

        var syntax = (MethodDeclarationSyntax)context.Node;
        if (method.DeclaredAccessibility != Accessibility.Private)
        {
            var modifier = syntax.Modifiers.FirstOrDefault(static token =>
                token.Kind()
                    is SyntaxKind.PublicKeyword
                        or SyntaxKind.InternalKeyword
                        or SyntaxKind.ProtectedKeyword
                        or SyntaxKind.PrivateKeyword
            );
            var accessibility = method.DeclaredAccessibility switch
            {
                Accessibility.ProtectedOrInternal => "protected internal",
                Accessibility.ProtectedAndInternal => "private protected",
                var value => value.ToString().ToLowerInvariant()
            };
            context.ReportDiagnostic(
                Diagnostic.Create(
                    Errors.NonPrivateExecute,
                    (modifier.RawKind == 0 ? syntax.Identifier : modifier).GetLocation(),
                    method.ContainingType.Name,
                    accessibility));
        }

        if (StepExecution.IsComposition(context, method, symbols))
        {
            CheckComposition(context, syntax, symbols, marker, method.ContainingType);
        }
        else if (StepExecution.FindLeafContract(method, symbols) is { } contract)
        {
            foreach (var outcome in BoundLeafOutcomes.Read(context, contract, symbols))
            {
                if (outcome is
                    {
                        Kind: BoundLeafOutcomes.OutcomeKind.Valid,
                        Expression: InvocationExpressionSyntax { ArgumentList.Arguments: { Count: 1 } args },
                        Method: { } target
                    })
                {
                    CheckProjection(context, args[0].Expression, target.Name, symbols);
                }
            }
        }
    }

    private static void CheckComposition(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        KnownTypeSymbols symbols,
        INamedTypeSymbol marker,
        INamedTypeSymbol owner)
    {
        var factories = new CompositionFactoryCheck(
            context.SemanticModel,
            syntax,
            owner,
            symbols,
            context.CancellationToken);
        var guardedValues = new GuardedValueCheck(context, factories, marker, symbols);
        Action<Diagnostic> reportProjection = guardedValues.RecordProjection;
        foreach (var node in syntax.DescendantNodes())
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case SelectClauseSyntax select
                    when CompositionOperations.RunsSelectedStep(
                        context.SemanticModel,
                        select,
                        symbols,
                        context.CancellationToken):
                    break;
                case SelectClauseSyntax select:
                    CheckProjection(
                        context,
                        select.Expression,
                        "select",
                        symbols,
                        allowResultAdvice: true,
                        reportProjection);
                    break;
                case LetClauseSyntax let:
                    CheckProjection(context, let.Expression, "let", symbols, reportProjection: reportProjection);
                    break;
                case LocalDeclarationStatementSyntax local:
                    foreach (var variable in local.Declaration.Variables)
                    {
                        if (variable.Initializer is { } initializer
                            && SymbolExtensions.Unwrap(initializer.Value)
                                is not (
                                    IdentifierNameSyntax
                                    or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax }))
                        {
                            CheckProjection(
                                context,
                                initializer.Value,
                                "local",
                                symbols,
                                reportProjection: reportProjection);
                        }
                    }
                    break;
                case InvocationExpressionSyntax call:
                    if (!factories.HasMismatch(call) && guardedValues.GetMethod(call) is { } method)
                    {
                        guardedValues.Check(call, method);
                        CheckInvocation(context, call, method, marker, symbols, reportProjection);
                    }
                    break;
                case ExpressionSyntax expression:
                    guardedValues.Check(expression);
                    break;
            }
        }
        guardedValues.ReportProjections();
    }

    private static void CheckInvocation(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        IMethodSymbol method,
        INamedTypeSymbol marker,
        KnownTypeSymbols symbols,
        Action<Diagnostic> reportProjection)
    {
        var name = method.Name;
        if (name == "Select")
        {
            CheckSelect(context, call, method, symbols);
        }
        if (CompositionOperations.IsHiddenExecution(context, call, method, marker, symbols))
        {
            var step = ((IMethodSymbol)context.ContainingSymbol!).ContainingType;
            var diagnostic = FoamDiagnosticBuilder
                .Create(Errors.HiddenStepExecution, call.Expression.GetLocation())
                .Step(step.TypeName())
                .What(string.Format(StepUsageAnalyzer_CheckInvocation_What, step, call))
                .Found(string.Format(StepUsageAnalyzer_CheckInvocation_Found, method.ToDisplayString()));
            if (call.Parent is ArrowExpressionClauseSyntax or ReturnStatementSyntax
                && name == "RunAsync"
                && call.Expression is MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax receiver }
                && context.SemanticModel.GetSymbolInfo(receiver, context.CancellationToken).Symbol
                    is IMethodSymbol factory
                && CompositionFactoryCheck.IsFactory(factory, context.Compilation, symbols))
            {
                diagnostic.FixWithMessage(
                    receiver.ToString(),
                    string.Format(StepUsageAnalyzer_CheckInvocation_Fix, receiver));
            }
            else
            {
                diagnostic.Guide(StepUsageAnalyzer_CheckInvocation_Guide);
            }
            context.ReportDiagnostic(diagnostic.Avoid(StepUsageAnalyzer_CheckInvocation_Avoid).BuildDiagnostic());
            return;
        }

        if (CompositionOperations.IsFactory(method, symbols) || !CompositionOperations.IsFramework(method, marker))
        {
            return;
        }

        var args = call.ArgumentList.Arguments;
        if (name == "ParallelForEach" && method.ContainingType.IsDefinition(symbols.Flow))
        {
            CheckMaxDegreeOfParallelism(context, call);
        }
        if (name == "Do"
            && args.Count == 1
            && call.Expression is MemberAccessExpressionSyntax member)
        {
            CheckDiscard(context, call, member.Expression, args[0].Expression, symbols);
        }
        if (CompositionOperationTable.Has(name, CompositionOperationFlags.LeafOutcome)
            && args.Count == 1)
        {
            CheckProjection(context, args[0].Expression, name, symbols, reportProjection: reportProjection);
        }
        if (name == "Map"
            && args.Count == 1
            && SymbolExtensions.Unwrap(args[0].Expression) is LambdaExpressionSyntax lambda)
        {
            if (lambda.Body is ExpressionSyntax projection)
            {
                CheckProjection(context, projection, name, symbols, allowResultAdvice: true, reportProjection);
            }
            else if (lambda.Body is BlockSyntax block)
            {
                CheckMapBlock(context, block, symbols, reportProjection);
            }
        }
        if (name == "Provide" && args.Count is 2 or 3)
        {
            CheckProjection(
                context,
                SymbolExtensions.ArgumentFor(args, 1, "resource"),
                name,
                symbols,
                reportProjection: reportProjection);
        }
    }

    private static void CheckMaxDegreeOfParallelism(SyntaxNodeAnalysisContext context, InvocationExpressionSyntax call)
    {
        // An omitted argument has the constant value -1.
        if (context.SemanticModel.GetOperation(call, context.CancellationToken) is not IInvocationOperation invocation
            || invocation.Arguments.FirstOrDefault(static argument =>
                argument.Parameter?.Name == "maxDegreeOfParallelism"
            )
                is not { Value: { ConstantValue: { HasValue: true, Value: int limit } } value }
            || limit is -1 or > 0)
        {
            return;
        }

        var source = SymbolExtensions.ArgumentFor(call.ArgumentList.Arguments, 0, "source");
        var step = CompositionName(context);
        context.ReportDiagnostic(
            FoamDiagnosticBuilder
                .Create(Errors.InvalidMaxDegreeOfParallelism, value.Syntax.GetLocation())
                .What(string.Format(StepUsageAnalyzer_CheckMaxDegreeOfParallelism_What, source, step, limit))
                .Found(StepUsageAnalyzer_CheckMaxDegreeOfParallelism_Found)
                .Guide(StepUsageAnalyzer_CheckMaxDegreeOfParallelism_Guide)
                .Step(step)
                .BuildDiagnostic());
    }

    private static void CheckSelect(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        IMethodSymbol method,
        KnownTypeSymbols symbols)
    {
        if (method.TypeArguments.Length != 2
            || !CompositionOperations.IsComputation(method.TypeArguments[1], symbols)
            || !(
                SymbolEqualityComparer.Default.Equals(
                    method.ContainingType,
                    context.Compilation.GetTypeByMetadataName("System.Linq.Enumerable"))
                || SymbolEqualityComparer.Default.Equals(
                    method.ContainingType,
                    context.Compilation.GetTypeByMetadataName("System.Linq.ImmutableArrayExtensions"))))
        {
            return;
        }

        var args = call.ArgumentList.Arguments;
        var source = method.ReducedFrom is null
            ? SymbolExtensions.ArgumentFor(args, 0, "source")
            : call.Expression switch
            {
                MemberAccessExpressionSyntax member => member.Expression,
                MemberBindingExpressionSyntax => call.Ancestors()
                    .OfType<ConditionalAccessExpressionSyntax>()
                    .FirstOrDefault()
                    ?.Expression,
                _ => null
            };
        var step = ((IMethodSymbol)context.ContainingSymbol!).ContainingType;
        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.StepsThatNeverRun, call.GetLocation())
            .Step(step.TypeName())
            .What(string.Format(StepUsageAnalyzer_CheckSelect_What, call, step))
            .Found(StepUsageAnalyzer_CheckSelect_Found);
        // Task.WhenAll takes a sequence, so an author who writes this wants the steps to overlap.
        var overlaps =
            call.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax outerCall }
            && SymbolExtensions.NameOf(outerCall.Expression) == "WhenAll";
        var guide = source is null
            ? (overlaps ? StepUsageAnalyzer_CheckSelect_GuideParallel : StepUsageAnalyzer_CheckSelect_GuideForEach)
            : string.Format(
                overlaps
                    ? StepUsageAnalyzer_CheckSelect_GuideParallelSource
                    : StepUsageAnalyzer_CheckSelect_GuideForEachSource,
                source);
        if (source is not null
            && call.Expression is MemberAccessExpressionSyntax
            && method.ReducedFrom is not null
            && method.Parameters[0].Type is INamedTypeSymbol { DelegateInvokeMethod.Parameters.Length: 1 }
            && args.Count == 1
            && args[0] is { NameColon: null, Expression: LambdaExpressionSyntax { Body: ExpressionSyntax } lambda }
            && FindSelectTarget(context, call, symbols) is { } target)
        {
            var each = $"global::Foam.Flow.ForEach({source}, {lambda})";
            diagnostic.FixWithMessage(
                target.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Map" } map
                && call.Parent is LambdaExpressionSyntax outer
                    ? $"{map.Expression}.Then({outer.ReplaceNode(call, SyntaxFactory.ParseExpression(each))})"
                    : each,
                guide);
        }
        else
        {
            diagnostic.Guide(guide);
        }

        context.ReportDiagnostic(diagnostic.BuildDiagnostic());
    }

    private static InvocationExpressionSyntax? FindSelectTarget(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        KnownTypeSymbols symbols)
    {
        var argument = (call.Parent is LambdaExpressionSyntax lambda ? lambda.Parent : call.Parent) as ArgumentSyntax;
        if (argument?.Parent is not ArgumentListSyntax { Arguments.Count: 1, Parent: InvocationExpressionSyntax target }
            || context.SemanticModel.GetSymbolInfo(target, context.CancellationToken).Symbol is not IMethodSymbol method
            || !(
                call.Parent == argument && method.Name == "Ok" && method.ContainingType.IsDefinition(symbols.Flow)
                || call.Parent is LambdaExpressionSyntax
                    && method.Name == "Map"
                    && target.Expression is MemberAccessExpressionSyntax { Name: IdentifierNameSyntax }
                    && method.ContainingType.IsDefinition(symbols.StepExtensions)))
        {
            return null;
        }

        ExpressionSyntax current = target;
        while (true)
        {
            switch (current.Parent)
            {
                case ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax methodDeclaration }
                    when methodDeclaration == context.Node:
                case ReturnStatementSyntax { Parent.Parent: MethodDeclarationSyntax declaration }
                    when declaration == context.Node:
                    return target;
                case ParenthesizedExpressionSyntax parens:
                    current = parens;
                    break;
                case MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax outer } member
                    when member.Expression == current
                        && context.SemanticModel.GetSymbolInfo(outer, context.CancellationToken).Symbol
                            is IMethodSymbol operation
                        && operation.ContainingType.IsDefinition(symbols.StepExtensions):
                    current = outer;
                    break;
                case LambdaExpressionSyntax
                {
                    Parent: ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax continuation }
                }
                    when context.SemanticModel.GetSymbolInfo(continuation, context.CancellationToken).Symbol
                        is IMethodSymbol bind
                        && CompositionOperationTable.Has(bind.Name, CompositionOperationFlags.Continuation)
                        && bind.ContainingType.IsDefinition(symbols.StepExtensions):
                    current = continuation;
                    break;
                default:
                    return null;
            }
        }
    }

    private static void CheckMapBlock(
        SyntaxNodeAnalysisContext context,
        BlockSyntax block,
        KnownTypeSymbols symbols,
        Action<Diagnostic> reportProjection)
    {
        foreach (var node in block.DescendantNodes())
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case ExpressionSyntax expression
                    when expression is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax:
                    // The composition walk already checks local initializers.
                    if (expression.Parent
                        is not EqualsValueClauseSyntax { Parent.Parent.Parent: LocalDeclarationStatementSyntax })
                    {
                        CheckProjection(context, expression, "Map", symbols, reportProjection: reportProjection);
                    }
                    break;
                case ReturnStatementSyntax
                {
                    Expression: IdentifierNameSyntax or MemberAccessExpressionSyntax
                } statement:
                    CheckProjection(context, statement.Expression, "Map", symbols, reportProjection: reportProjection);
                    break;
            }
        }
    }

    // The exact value type, especially for a target-typed lambda, is only
    // available once the compiler has bound the generated factories.
    private static void CheckDiscard(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        ExpressionSyntax source,
        ExpressionSyntax operand,
        KnownTypeSymbols symbols)
    {
        var info = context.SemanticModel.GetTypeInfo(operand, context.CancellationToken);
        var type = info.ConvertedType ?? info.Type;
        if (type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke })
        {
            type = invoke.ReturnType;
        }
        var step = type.IsDefinition(symbols.Step)
            ? (INamedTypeSymbol)type!
            : type?.AllInterfaces.FirstOrDefault(i => i.IsDefinition(symbols.Step));
        if (step?.TypeArguments[0] is { TypeKind: not TypeKind.Error } value
            && !value.IsDefinition(symbols.Unit))
        {
            var location = operand.GetLocation();
            var stepName = CompositionName(context);
            var valueType = value.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var diagnostic = FoamDiagnosticBuilder.Create(Errors.DiscardedSuccessfulValue, location).Step(stepName);
            var result =
                context.SemanticModel.GetTypeInfo(expression, context.CancellationToken).Type as INamedTypeSymbol;
            if (result?.IsDefinition(symbols.Step) == true
                && SymbolEqualityComparer.IncludeNullability.Equals(result.TypeArguments[0], value)
                && FixSuggestion.ReadCode(source) is { } primary
                && FixSuggestion.ReadCode(operand) is { } continuation)
            {
                diagnostic.FixChoicesWithMessage(
                    [new FixSuggestion.KeepContinuation(primary, continuation)],
                    CompositionStyle.Fluent,
                    StepUsageAnalyzer_CheckDiscard_Fix);
            }
            Report(
                context,
                Errors.DiscardedSuccessfulValue,
                location,
                diagnostic.BuildWithOptionalFixArgument(
                    expression.ToString(),
                    stepName,
                    operand.ToString(),
                    valueType));
        }
    }

    private static string CompositionName(SyntaxNodeAnalysisContext context)
        => context
            .SemanticModel.GetDeclaredSymbol((MethodDeclarationSyntax)context.Node, context.CancellationToken)!
            .ContainingType.ToDisplayString();

    private static void Report(
        SyntaxNodeAnalysisContext context,
        DiagnosticDescriptor descriptor,
        Location location,
        DiagnosticInfo diagnostic)
        => context.ReportDiagnostic(
            Diagnostic.Create(
                descriptor,
                location,
                diagnostic.Properties.ToRoslyn(descriptor.Id),
                diagnostic.Arguments.ToArray()));

    private static void CheckProjection(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        string kind,
        KnownTypeSymbols symbols,
        bool allowResultAdvice = false,
        Action<Diagnostic>? reportProjection = null)
    {
        expression = SymbolExtensions.Unwrap(expression);
        while (
            expression is PostfixUnaryExpressionSyntax suppression
            && suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression)
        )
        {
            expression = SymbolExtensions.Unwrap(suppression.Operand);
            allowResultAdvice = false;
        }

        var typeInfo = context.SemanticModel.GetTypeInfo(expression, context.CancellationToken);
        var stepType =
            CompositionOperations.IsComputation(typeInfo.Type, symbols) || typeInfo.Type.IsDefinition(symbols.Failure)
                ? typeInfo.Type
                : FindComputationConversion(context, expression, typeInfo, symbols);
        if (stepType is not null)
        {
            var step = ((IMethodSymbol)context.ContainingSymbol!).ContainingType;
            var diagnostic = FoamDiagnosticBuilder
                .Create(Errors.UnexecutedStep, expression.GetLocation())
                .Step(step.TypeName())
                .What(string.Format(StepUsageAnalyzer_CheckProjection_What, expression, step))
                .Found(string.Format(StepUsageAnalyzer_CheckProjection_Found, kind, stepType));
            AddProjectionFix(
                diagnostic,
                context,
                expression,
                kind,
                symbols,
                allowResultAdvice && typeInfo.Type.IsDefinition(symbols.Result));
            (reportProjection ?? context.ReportDiagnostic)(diagnostic.BuildDiagnostic());
            return;
        }

        // A projection widened to object can hide an unexecuted step in one arm.
        switch (expression)
        {
            case CastExpressionSyntax cast:
                CheckProjection(context, cast.Expression, kind, symbols, reportProjection: reportProjection);
                break;
            case BinaryExpressionSyntax conversion when conversion.IsKind(SyntaxKind.AsExpression):
                CheckProjection(context, conversion.Left, kind, symbols, reportProjection: reportProjection);
                break;
            case BinaryExpressionSyntax coalesce when coalesce.IsKind(SyntaxKind.CoalesceExpression):
                CheckProjection(context, coalesce.Left, kind, symbols, reportProjection: reportProjection);
                CheckProjection(context, coalesce.Right, kind, symbols, reportProjection: reportProjection);
                break;
            case ConditionalExpressionSyntax conditional:
                CheckProjection(context, conditional.WhenTrue, kind, symbols, reportProjection: reportProjection);
                CheckProjection(context, conditional.WhenFalse, kind, symbols, reportProjection: reportProjection);
                break;
            case SwitchExpressionSyntax match:
                foreach (var arm in match.Arms)
                {
                    CheckProjection(context, arm.Expression, kind, symbols, reportProjection: reportProjection);
                }
                break;
        }
    }

    private static ITypeSymbol? FindComputationConversion(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        TypeInfo typeInfo,
        KnownTypeSymbols symbols)
    {
        var model = context.SemanticModel;
        var cancellationToken = context.CancellationToken;
        var contextualConversion = SymbolEqualityComparer.Default.Equals(typeInfo.Type, typeInfo.ConvertedType)
            ? default
            : model.GetConversion(expression, cancellationToken);
        var contextualOperator = contextualConversion.IsUserDefined ? contextualConversion.MethodSymbol : null;
        if (contextualOperator is null && expression is not CastExpressionSyntax)
        {
            return null;
        }

        var operation = model.GetOperation(expression, cancellationToken);
        if (contextualOperator is not null
            && (
                ReturnsComputation(contextualOperator, symbols)
                || CompositionOperations.IsComputation(typeInfo.ConvertedType, symbols)))
        {
            // The contextual operator can be followed by a standard widening conversion.
            for (var parent = operation?.Parent; parent is IConversionOperation conversion; parent = conversion.Parent)
            {
                if (SymbolEqualityComparer.Default.Equals(conversion.OperatorMethod, contextualOperator))
                {
                    if (!IsLiftedFromEmptyNullable(conversion, contextualOperator))
                    {
                        return ReturnsComputation(contextualOperator, symbols)
                            ? contextualOperator.ReturnType
                            : typeInfo.ConvertedType;
                    }

                    break;
                }
            }
        }

        if (expression is CastExpressionSyntax)
        {
            while (operation is IConversionOperation conversion)
            {
                if (conversion.OperatorMethod is { } method
                    && ReturnsComputation(method, symbols)
                    && !IsLiftedFromEmptyNullable(conversion, method))
                {
                    return method.ReturnType;
                }

                operation = conversion.Operand;
            }
        }

        return null;
    }

    private static void AddProjectionFix(
        FoamDiagnosticBuilder diagnostic,
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        string kind,
        KnownTypeSymbols symbols,
        bool canContinueWithResult)
    {
        if (canContinueWithResult && IsInlineResult(context, expression, symbols))
        {
            diagnostic.Guide(
                kind == "Map"
                    ? StepUsageAnalyzer_AddProjectionFix_Guide
                    : StepUsageAnalyzer_AddProjectionFix_GuideQueryProjection);
            return;
        }

        diagnostic
            .Guide(StepUsageAnalyzer_AddProjectionFix_GuideReturnedStep)
            .Avoid(StepUsageAnalyzer_AddProjectionFix_Avoid);
        if (expression is not InvocationExpressionSyntax projected
            || context.SemanticModel.GetSymbolInfo(projected, context.CancellationToken).Symbol
                is not IMethodSymbol factory
            || !CompositionFactoryCheck.IsFactory(factory, context.Compilation, symbols))
        {
            return;
        }

        if (kind == "Ok"
            && ((IMethodSymbol)context.ContainingSymbol!).ReturnType.IsDefinition(symbols.Step)
            && expression.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax ok }
            && ok.Parent is ArrowExpressionClauseSyntax or ReturnStatementSyntax or LambdaExpressionSyntax)
        {
            diagnostic.FixWithMessage(
                expression.ToString(),
                string.Format(StepUsageAnalyzer_AddProjectionFix_Fix, expression));
            return;
        }
        if (expression.Parent is LetClauseSyntax let)
        {
            var fix = $"from {let.Identifier.Text} in {expression}";
            diagnostic.FixWithMessage(fix, string.Format(StepUsageAnalyzer_AddProjectionFix_Fix, fix));
            return;
        }

        var continuation = expression.Parent switch
        {
            SimpleLambdaExpressionSyntax
            {
                Parent: ArgumentSyntax
                {
                    Parent.Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax map }
                }
            } lambda when kind == "Map" => (Source: map.Expression, Name: lambda.Parameter.Identifier.Text),
            SelectClauseSyntax
            {
                Parent: QueryBodySyntax { Clauses.Count: 0, Continuation: null, Parent: QueryExpressionSyntax query }
            } when query.FromClause.Type is null => (
                Source: query.FromClause.Expression,
                Name: query.FromClause.Identifier.Text),
            _ => default
        };
        if (continuation.Source is not null)
        {
            var result = "stepResult";
            var names = new HashSet<string>(
                expression
                    .SyntaxTree.GetRoot(context.CancellationToken)
                    .DescendantTokens()
                    .Where(static token => token.IsKind(SyntaxKind.IdentifierToken))
                    .Select(static token => token.ValueText),
                StringComparer.Ordinal);
            while (names.Contains(result))
            {
                result += "_";
            }
            diagnostic.FixWithMessage(
                new FixSuggestion.KeepValue(
                    continuation.Source.ToString(),
                    continuation.Name,
                    expression.ToString(),
                    result),
                StepUsageAnalyzer_AddProjectionFix_Fix);
        }
    }

    private static bool IsInlineResult(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        KnownTypeSymbols symbols)
        => SymbolExtensions.Unwrap(expression) switch
        {
            ConditionalExpressionSyntax conditional => IsInlineResult(context, conditional.WhenTrue, symbols)
                && IsInlineResult(context, conditional.WhenFalse, symbols),
            SwitchExpressionSyntax match => match.Arms.Count > 0
                && match.Arms.All(arm => IsInlineResult(context, arm.Expression, symbols)),
            InvocationExpressionSyntax call => context
                .SemanticModel.GetSymbolInfo(call, context.CancellationToken)
                .Symbol
                is IMethodSymbol { Name: "Ok" or "Error" } method
                && method.ContainingType.IsDefinition(symbols.Flow),
            _ => false
        };

    private static bool ReturnsComputation(IMethodSymbol method, KnownTypeSymbols symbols)
        => CompositionOperations.IsComputation(
            GetNullableUnderlyingType(method.ReturnType) ?? method.ReturnType,
            symbols);

    private static bool IsLiftedFromEmptyNullable(IConversionOperation conversion, IMethodSymbol method)
    {
        var operand = conversion.Operand;
        var parameterType = method.Parameters[0].Type;
        return parameterType.IsValueType
            && GetNullableUnderlyingType(operand.Type) is { } operandType
            && SymbolEqualityComparer.Default.Equals(operandType, parameterType)
            && GetNullableUnderlyingType(conversion.Type) is not null
            && IsEmptyNullable(operand);
    }

    private static bool IsEmptyNullable(IOperation operand)
    {
        while (
            operand
                is IConversionOperation
            {
                Conversion: { Exists: true, IsUserDefined: false, MethodSymbol: null },
                OperatorMethod: null
            } conversion
            && GetNullableUnderlyingType(conversion.Type) is not null
            && GetNullableUnderlyingType(conversion.Operand.Type) is not null
        )
        {
            operand = conversion.Operand;
        }

        return operand
            is { ConstantValue: { HasValue: true, Value: null } }
                or IDefaultValueOperation
                or IObjectCreationOperation { Arguments.IsEmpty: true };
    }

    private static ITypeSymbol? GetNullableUnderlyingType(ITypeSymbol? type)
        => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : null;
}
