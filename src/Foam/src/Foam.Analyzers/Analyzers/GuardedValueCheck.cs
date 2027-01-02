using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks guarded steps in copied values without treating the step operands of a plan as data.
/// </summary>
internal sealed class GuardedValueCheck(
    SyntaxNodeAnalysisContext context,
    CompositionFactoryCheck factories,
    INamedTypeSymbol marker,
    KnownTypeSymbols symbols)
{
    private readonly Dictionary<ExpressionSyntax, SymbolInfo> _bindings = [];
    private readonly Dictionary<INamedTypeSymbol, List<StepRequirement>?> _requirements =
    [
        with(SymbolEqualityComparer.Default)
    ];
    private PlanPositionCheck? _planPositions;
    private PlanPositionCheck? _planPositionsWithCompilerErrors;
    private List<Diagnostic>? _projections;
    private List<Diagnostic>? _taskProjections;
    private List<Diagnostic>? _resultUses;
    private List<Diagnostic>? _privateUses;
    private HashSet<TextSpan>? _reported;

    public IMethodSymbol? GetMethod(ExpressionSyntax expression) => ReadBinding(expression).Symbol as IMethodSymbol;

    public void Check(ExpressionSyntax expression, IMethodSymbol? method = null)
    {
        var step = expression switch
        {
            InvocationExpressionSyntax => method?.ReturnType,
            BaseObjectCreationExpressionSyntax or WithExpressionSyntax or DefaultExpressionSyntax => context
                .SemanticModel.GetTypeInfo(expression, context.CancellationToken)
                .Type,
            LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.DefaultLiteralExpression) => context
                .SemanticModel.GetTypeInfo(expression, context.CancellationToken)
                .ConvertedType,
            SimpleNameSyntax or MemberAccessExpressionSyntax when MayBeMethodGroup(expression) => ReadMethodGroup(
                expression),
            _ => null
        };
        var stored = step is null ? ReadStored(expression) : null;
        step ??= stored;
        if (step is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            step = nullable.TypeArguments[0];
        }
        if (step is not INamedTypeSymbol named
            || !StepRequirement.HasContract(named, context.Compilation, symbols))
        {
            return;
        }
        if (!_requirements.TryGetValue(named, out var requirements))
        {
            requirements = StepRequirement.Read(named, context.Compilation, symbols, context.CancellationToken);
            _requirements.Add(named, requirements);
        }
        if (requirements is null)
        {
            return;
        }
        if (IsPlanPosition(expression))
        {
            if (method?.HasAttribute(symbols.StepFactoryAttribute) == true)
            {
                CheckInheritedFactoryRequirements(expression, named);
            }
            return;
        }

        var use = expression;
        while (FindEnclosingResult(use) is { } enclosing)
        {
            use = enclosing;
        }
        if (stored is not null && !PassesOnStep(use)
            || factories.HasCompilerErrorBefore(context.Node)
            || HasDedicatedError(expression, use, method, stored is not null))
        {
            return;
        }

        if (stored is null || !HasReportedSource(expression))
        {
            context.ReportDiagnostic(
                CreateDiagnostic(
                    expression,
                    context.ContainingSymbol!.ContainingType,
                    requirements,
                    stored is not null));
        }
        for (var site = expression; site is not null; site = FindEnclosingResult(site))
        {
            (_reported ??= []).Add(site.Span);
        }
    }

    private void CheckInheritedFactoryRequirements(ExpressionSyntax expression, INamedTypeSymbol step)
    {
        // Generated factories may not be bound when the plan is inspected.
        var owner = context.ContainingSymbol!.ContainingType;
        var imports = ImportedStepContracts.For(context.Compilation);
        if (imports.ReadComposedRequirements(step, owner, context.CancellationToken, inheritedOnly: true)
                is not { Conditions: { } conditions } requirements
            || factories.HasCompilerErrorBefore(context.Node))
        {
            return;
        }

        var name = owner.GetStepIdentity().DisplayName;
        var rule = requirements.ReportMissingInput ? Errors.MissingInputCondition : Errors.UnexecutedStep;
        var guide =
            requirements.HasLocalHandwrittenResult ? StepRequirement_LocalHandwrittenResultGuide
            : requirements.OnResult ? PlanAnalysis_AnalyzeUnsupported_GuideGuardedDerivedStepResult
            : PlanAnalysis_AnalyzeUnsupported_GuideGuardedDerivedStepValue;
        context.ReportDiagnostic(
            FoamDiagnosticBuilder
                .Create(rule, expression.GetLocation())
                .Step(name)
                .What(
                    string.Format(
                        PlanAnalysis_AnalyzeUnsupported_WhatGuardedStepValue,
                        DiagnosticSource.Quote(expression),
                        name,
                        conditions))
                .Found(PlanAnalysis_AnalyzeUnsupported_FoundGuardedStepValue)
                .Guide(guide)
                .BuildDiagnostic());
    }

    public static Diagnostic CreateDiagnostic(
        ExpressionSyntax expression,
        INamedTypeSymbol owner,
        List<StepRequirement> requirements,
        bool stored)
    {
        var hasResult = requirements.Exists(static requirement => requirement.OnResult);
        var conditions = hasResult
            ? GuardedStepUse.FormatRequirements(requirements)
            : string.Join(", ", requirements.Select(static requirement => $"'{requirement.Condition}'").Distinct());
        var guide =
            requirements.Exists(static requirement => requirement.IsLocalHandwrittenResult)
                ? StepRequirement_LocalHandwrittenResultGuide
            : hasResult ? GuardedValueCheck_Check_GuideResult
            : stored ? GuardedValueCheck_Check_GuideStoredStep : GuardedValueCheck_Check_Guide;
        return FoamDiagnosticBuilder
            .Create(Errors.UnexecutedStep, expression.GetLocation())
            .Step(owner.TypeName())
            .What(
                string.Format(
                    stored ? GuardedValueCheck_Check_WhatStoredStep : GuardedValueCheck_Check_WhatInlineStep,
                    expression,
                    owner))
            .Found(string.Format(GuardedValueCheck_Check_Found, conditions))
            .Guide(guide)
            .BuildDiagnostic();
    }

    public void RecordProjection(Diagnostic diagnostic, bool isTask)
    {
        (isTask ? _taskProjections ??= [] : _projections ??= []).Add(diagnostic);
    }

    public void RecordResultUse(SyntaxNode use, Diagnostic diagnostic)
    {
        if (!factories.IsRejectedExpression(use) && !HasDedicatedCallError(use))
        {
            (_resultUses ??= []).Add(diagnostic);
        }
    }

    public void RecordPrivateUse(ExpressionSyntax use, Diagnostic diagnostic)
    {
        if (!HasDedicatedCallError(use))
        {
            (_privateUses ??= []).Add(diagnostic);
        }
    }

    private bool HasDedicatedCallError(SyntaxNode use)
        => use.Ancestors()
            .OfType<InvocationExpressionSyntax>()
            .Any(call =>
                use is ExpressionSyntax result
                    && HandlerRules.ReportsStepFromMapError(
                        call,
                        result,
                        context.SemanticModel,
                        symbols,
                        context.CancellationToken)
                || GetMethod(call) is { } method
                    && CompositionOperations.IsHiddenExecution(context, call, method, marker, symbols)
            );

    public bool ReportProjections()
    {
        var reportedResultUse = _reported is { Count: > 0 };
        foreach (var diagnostic in _projections ?? [])
        {
            if (_reported?.Contains(diagnostic.Location.SourceSpan) is not true)
            {
                context.ReportDiagnostic(diagnostic);
                reportedResultUse |= diagnostic.Id == Errors.UnexecutedStep.Id;
            }
        }

        // Existing reports can name the step itself or its guard rather than the task that holds it.
        foreach (var diagnostic in _taskProjections ?? [])
        {
            var span = diagnostic.Location.SourceSpan;
            if (_reported?.Any(span.Contains) is not true
                && _projections?.Any(projection =>
                    projection.Id == Errors.UnexecutedStep.Id && projection.Location.SourceSpan.OverlapsWith(span)
                )
                    is not true)
            {
                context.ReportDiagnostic(diagnostic);
                (_reported ??= []).Add(span);
                reportedResultUse = true;
            }
        }

        foreach (var diagnostic in _resultUses ?? [])
        {
            var span = diagnostic.Location.SourceSpan;
            // A projection already has advice specific to the enclosing operation.
            if (_projections?.Any(projection =>
                    projection.Id == Errors.UnexecutedStep.Id && projection.Location.SourceSpan.Contains(span)
                )
                    is not true
                && (_reported ??= []).Add(span))
            {
                context.ReportDiagnostic(diagnostic);
                reportedResultUse = true;
            }
        }
        foreach (var diagnostic in _privateUses ?? [])
        {
            var span = diagnostic.Location.SourceSpan;
            if (_projections?.Any(projection => projection.Location.SourceSpan.Contains(span)) is not true
                && (_reported ??= []).Add(span))
            {
                context.ReportDiagnostic(diagnostic);
            }
        }
        return reportedResultUse;
    }

    private SymbolInfo ReadBinding(ExpressionSyntax expression)
    {
        if (!_bindings.TryGetValue(expression, out var binding))
        {
            binding = context.SemanticModel.GetSymbolInfo(expression, context.CancellationToken);
            _bindings.Add(expression, binding);
        }
        return binding;
    }

    private ITypeSymbol? ReadMethodGroup(ExpressionSyntax expression)
    {
        var site = expression;
        while (site.Parent is ParenthesizedExpressionSyntax parentheses)
        {
            site = parentheses;
        }
        IMethodSymbol? method;
        if (site.Parent is CastExpressionSyntax cast && cast.Expression == site)
        {
            method = OperationBinding.Read(context.SemanticModel, cast, context.CancellationToken)
                is IDelegateCreationOperation { Target: IMethodReferenceOperation reference }
                ? reference.Method
                : null;
        }
        else
        {
            var binding = ReadBinding(expression);
            method = binding.Symbol as IMethodSymbol;
            if (method is null && !binding.CandidateSymbols.IsEmpty)
            {
                // A method group converted to Delegate or object may only have candidates in SymbolInfo.
                method = (
                    OperationBinding.Read(context.SemanticModel, expression, context.CancellationToken)
                    as IMethodReferenceOperation)?.Method;
            }
        }
        return method?.ReturnType;
    }

    private ITypeSymbol? ReadStored(ExpressionSyntax expression)
    {
        if (expression
                is not (
                    IdentifierNameSyntax
                    or MemberAccessExpressionSyntax
                    or ElementAccessExpressionSyntax
                    or ConditionalAccessExpressionSyntax
                    or ThisExpressionSyntax)
            || expression.Parent switch
            {
                MemberAccessExpressionSyntax member => member.Name == expression,
                ConditionalAccessExpressionSyntax access => access.WhenNotNull == expression,
                AssignmentExpressionSyntax assignment => assignment.Left == expression,
                MemberBindingExpressionSyntax or BaseExpressionColonSyntax or NameEqualsSyntax => true,
                _ => SyntaxFacts.IsInNamespaceOrTypeContext(expression)
            })
        {
            return null;
        }

        var type = expression switch
        {
            IdentifierNameSyntax or MemberAccessExpressionSyntax => ReadBinding(expression).Symbol switch
            {
                IFieldSymbol field => field.Type,
                IPropertySymbol property => property.Type,
                ILocalSymbol local => local.Type,
                IParameterSymbol parameter => parameter.Type,
                IRangeVariableSymbol => ReadType(expression),
                _ => null
            },
            ConditionalAccessExpressionSyntax { WhenNotNull: InvocationExpressionSyntax } => null,
            _ => ReadType(expression)
        };
        return type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke } ? invoke.ReturnType : type;
    }

    private ITypeSymbol? ReadType(ExpressionSyntax expression)
        => context.SemanticModel.GetTypeInfo(expression, context.CancellationToken).Type;

    private bool HasReportedSource(ExpressionSyntax expression)
    {
        if (_reported is null && _projections is null)
        {
            return false;
        }

        // Follow a copied value back to its binding, not to unrelated diagnostics in Execute.
        while (
            (
                expression switch
                {
                    MemberAccessExpressionSyntax member => member.Expression,
                    ElementAccessExpressionSyntax element => element.Expression,
                    ConditionalAccessExpressionSyntax conditional => conditional.Expression,
                    _ => null
                })
                is { } receiver
        )
        {
            expression = receiver;
        }
        var symbol = expression is IdentifierNameSyntax ? ReadBinding(expression).Symbol : null;
        if (symbol is not (ILocalSymbol or IParameterSymbol or IRangeVariableSymbol)
            || symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(context.CancellationToken)
                is not { } declaration)
        {
            return false;
        }

        var source = declaration switch
        {
            VariableDeclaratorSyntax { Initializer.Value: { } initializer } => initializer,
            LetClauseSyntax let => let.Expression,
            FromClauseSyntax from => from.Expression,
            ForEachStatementSyntax loop => loop.Expression,
            ParameterSyntax parameter => ReadContinuationSource(parameter),
            _ => null
        };
        return source is not null
            && (
                _reported?.Any(source.Span.Contains) is true
                || _projections?.Any(issue => source.Span.Contains(issue.Location.SourceSpan)) is true);
    }

    private ExpressionSyntax? ReadContinuationSource(ParameterSyntax parameter)
        => (parameter.Parent is ParameterListSyntax list ? list.Parent : parameter.Parent)
            is AnonymousFunctionExpressionSyntax lambda
        && lambda.FirstAncestorOrSelf<ArgumentSyntax>()
            is { Parent.Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } call }
        && GetMethod(call) is { ReducedFrom: not null } method
        && PlanPositionCheck.IsFrameworkOperation(method, symbols)
            ? member.Expression
            : null;

    // Observing a member, testing or formatting the step does not pass on the step itself.
    private bool PassesOnStep(ExpressionSyntax use)
        => use.Parent switch
        {
            MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } member
                when call.Expression == member => IsPassingReceiver(call),
            ConditionalAccessExpressionSyntax { WhenNotNull: InvocationExpressionSyntax call } => IsPassingReceiver(
                call),
            InvocationExpressionSyntax
            or MemberAccessExpressionSyntax
            or ConditionalAccessExpressionSyntax
            or ElementAccessExpressionSyntax
            or IsPatternExpressionSyntax
            or SwitchExpressionSyntax
            or SwitchStatementSyntax
            or InterpolationSyntax
            or WithExpressionSyntax => false,
            BinaryExpressionSyntax binary => binary.Kind()
                is not (
                    SyntaxKind.IsExpression
                    or SyntaxKind.EqualsExpression
                    or SyntaxKind.NotEqualsExpression
                    or SyntaxKind.LessThanExpression
                    or SyntaxKind.GreaterThanExpression
                    or SyntaxKind.LessThanOrEqualExpression
                    or SyntaxKind.GreaterThanOrEqualExpression)
                && ReadType(binary)?.SpecialType != SpecialType.System_String,
            // Statements in Execute already report FOAM211; local reads inside a lambda are checked here.
            EqualsValueClauseSyntax { Parent.Parent.Parent: LocalDeclarationStatementSyntax statement }
                when statement.Parent?.Parent == context.Node => false,
            ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } => GetMethod(call) is { } method
                ? method.ReturnType.SpecialType != SpecialType.System_Boolean
                : OperationBinding.Read(context.SemanticModel, call, context.CancellationToken) is not INameOfOperation,
            _ => true
        };

    private bool IsPassingReceiver(InvocationExpressionSyntax call)
        => GetMethod(call) is { ReducedFrom: not null, ReturnType.SpecialType: not SpecialType.System_Boolean };

    public bool IsPlanPosition(SyntaxNode node)
        => (
            _planPositions ??= new(
                context.SemanticModel,
                context.Node,
                symbols,
                context.CancellationToken,
                GetMethod)).Contains(node);

    public bool IsPlanPositionWithCompilerErrors(SyntaxNode node)
        => (
            _planPositionsWithCompilerErrors ??= new(
                context.SemanticModel,
                context.Node,
                symbols,
                context.CancellationToken,
                GetMethod,
                factories.HasCompilerErrorIn)).Contains(node);

    private bool HasDedicatedError(
        ExpressionSyntax creation,
        ExpressionSyntax use,
        IMethodSymbol? target,
        bool readsStored)
    {
        if (creation is InvocationExpressionSyntax invocation
            && target is not null
            && (
                CompositionOperations.IsHiddenExecution(context, invocation, target, marker, symbols)
                || CompositionOperations.IsUnexpectedInvocation(context, invocation, target, marker, symbols)))
        {
            return true;
        }

        var call = use.Parent switch
        {
            InvocationExpressionSyntax invoked when invoked.Expression == use => invoked,
            MemberAccessExpressionSyntax member
                when member.Expression == use
                    && member.Parent is InvocationExpressionSyntax invoked
                    && invoked.Expression == member => invoked,
            ConditionalAccessExpressionSyntax { WhenNotNull: InvocationExpressionSyntax invoked } access
                when access.Expression == use => invoked,
            ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax invoked } => invoked,
            _ => null
        };
        if (call is not null && GetMethod(call) is { } method)
        {
            // A rejected invocation already reports passing a stored step to that call. A creation in an
            // argument is a separate operation unless the invocation itself executes or assumes the step.
            if (CompositionOperations.IsAssumption(method, symbols, context.CancellationToken)
                || CompositionOperations.IsHiddenExecution(context, call, method, marker, symbols)
                || (
                    readsStored
                    || call.Expression == use
                    || use.Parent is MemberAccessExpressionSyntax or ConditionalAccessExpressionSyntax)
                    && CompositionOperations.IsUnexpectedInvocation(context, call, method, marker, symbols))
            {
                return true;
            }
        }

        return creation
            .Ancestors()
            .OfType<LambdaExpressionSyntax>()
            .Any(lambda =>
                lambda.FirstAncestorOrSelf<ArgumentSyntax>() is { Parent.Parent: InvocationExpressionSyntax handler }
                && HandlerRules.ReportsStepFromMapError(
                    handler,
                    creation,
                    context.SemanticModel,
                    symbols,
                    context.CancellationToken)
            );
    }

    private ExpressionSyntax? FindEnclosingResult(ExpressionSyntax expression)
        => expression.Parent switch
        {
            ParenthesizedExpressionSyntax or CastExpressionSyntax => (ExpressionSyntax)expression.Parent,
            PostfixUnaryExpressionSyntax suppression
                when suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression) => suppression,
            BinaryExpressionSyntax binary
                when binary.IsKind(SyntaxKind.AsExpression) && binary.Left == expression
                    || binary.IsKind(SyntaxKind.CoalesceExpression) => binary,
            ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
                when CompositionOperations.IsOkOfStep(GetMethod(call), symbols) => call,
            ConditionalExpressionSyntax conditional when conditional.Condition != expression => conditional,
            SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax match } arm when arm.Expression == expression =>
                match,
            _ => null
        };

    private static bool MayBeMethodGroup(ExpressionSyntax expression)
        => !SyntaxFacts.IsInNamespaceOrTypeContext(expression)
        && expression.Parent switch
        {
            InvocationExpressionSyntax call => call.Expression != expression,
            MemberAccessExpressionSyntax => false,
            MemberBindingExpressionSyntax => false,
            _ => true
        };
}
