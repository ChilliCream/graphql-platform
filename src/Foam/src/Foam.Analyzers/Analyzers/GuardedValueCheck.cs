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
    private readonly Dictionary<SyntaxNode, bool> _planPositions = [];
    private readonly Dictionary<ExpressionSyntax, SymbolInfo> _bindings = [];
    private readonly Dictionary<INamedTypeSymbol, List<StepRequirement>?> _requirements =
    [
        with(SymbolEqualityComparer.Default)
    ];
    private List<Diagnostic>? _projections;
    private List<Diagnostic>? _resultUses;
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
            || !named.HasAttribute(symbols.StepAttribute)
                // A referenced step can have a handwritten contract. The plan enforces its conditions too.
                && (
                    !named.HasAttribute(symbols.StepContractAttribute)
                    || SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, context.Compilation.Assembly)))
        {
            return;
        }
        if (!_requirements.TryGetValue(named, out var requirements))
        {
            requirements = StepRequirement.Read(named, symbols, context.CancellationToken);
            _requirements.Add(named, requirements);
        }
        if (requirements is null || IsPlanPosition(expression))
        {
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
            var conditions = string.Join(
                ", ",
                requirements.Select(static requirement => $"'{requirement.Condition}'").Distinct());
            var owner = context.ContainingSymbol!.ContainingType;
            context.ReportDiagnostic(
                FoamDiagnosticBuilder
                    .Create(Errors.UnexecutedStep, expression.GetLocation())
                    .Step(owner.TypeName())
                    .What(
                        string.Format(
                            stored is null
                                ? GuardedValueCheck_Check_WhatInlineStep
                                : GuardedValueCheck_Check_WhatStoredStep,
                            expression,
                            owner))
                    .Found(string.Format(GuardedValueCheck_Check_Found, conditions))
                    .Guide(stored is null ? GuardedValueCheck_Check_Guide : GuardedValueCheck_Check_GuideStoredStep)
                    .BuildDiagnostic());
        }
        for (var site = expression; site is not null; site = FindEnclosingResult(site))
        {
            (_reported ??= []).Add(site.Span);
        }
    }

    public void RecordProjection(Diagnostic diagnostic) => (_projections ??= []).Add(diagnostic);

    public void RecordResultUse(Diagnostic diagnostic) => (_resultUses ??= []).Add(diagnostic);

    public void ReportProjections()
    {
        foreach (var diagnostic in _projections ?? [])
        {
            if (_reported?.Contains(diagnostic.Location.SourceSpan) is not true)
            {
                context.ReportDiagnostic(diagnostic);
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
            }
        }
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
            method = context.SemanticModel.GetOperation(cast, context.CancellationToken)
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
                    context.SemanticModel.GetOperation(expression, context.CancellationToken)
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
        && IsFrameworkOperation(method)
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
                : context.SemanticModel.GetOperation(call, context.CancellationToken) is not INameOfOperation,
            _ => true
        };

    private bool IsPassingReceiver(InvocationExpressionSyntax call)
        => GetMethod(call) is { ReducedFrom: not null, ReturnType.SpecialType: not SpecialType.System_Boolean };

    private bool IsFactory(IMethodSymbol method)
        => CompositionFactoryCheck.IsFactory(method, context.Compilation, symbols);

    public bool IsPlanPosition(SyntaxNode node)
    {
        if (!_planPositions.TryGetValue(node, out var isPlan))
        {
            isPlan = node.Parent switch
            {
                ArrowExpressionClauseSyntax arrow => arrow.Parent == context.Node,
                ReturnStatementSyntax statement => statement
                    .Ancestors()
                    .First(static ancestor =>
                        ancestor
                            is AnonymousFunctionExpressionSyntax
                                or LocalFunctionStatementSyntax
                                or MethodDeclarationSyntax
                    ) switch
                {
                    AnonymousFunctionExpressionSyntax lambda => IsPlanPosition(lambda),
                    var body => body == context.Node
                },
                SelectClauseSyntax select
                    when CompositionOperations.RunsSelectedStep(
                        context.SemanticModel,
                        select,
                        symbols,
                        context.CancellationToken) => IsPlanPosition(select.Parent!),
                FromClauseSyntax
                or WhereClauseSyntax
                or QueryBodySyntax
                or QueryExpressionSyntax
                or QueryContinuationSyntax
                or ParenthesizedExpressionSyntax => IsPlanPosition(node.Parent),
                PostfixUnaryExpressionSyntax suppression
                    when suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression) => IsPlanPosition(
                    suppression),
                CastExpressionSyntax cast
                    when cast.Expression == node
                        && (
                            ReadType(cast.Type).IsDefinition(symbols.Step)
                            || context.SemanticModel.GetOperation(cast, context.CancellationToken)
                                is IDelegateCreationOperation { Target: IMethodReferenceOperation }) => IsPlanPosition(
                    cast),
                ConditionalExpressionSyntax conditional when conditional.Condition != node => IsPlanPosition(
                    conditional),
                SwitchExpressionArmSyntax arm when arm.Expression == node => IsPlanPosition(arm.Parent!),
                AnonymousFunctionExpressionSyntax lambda when lambda.Body == node => IsPlanPosition(lambda),
                ArgumentSyntax argument when argument.Parent is ArgumentListSyntax { Parent: ExpressionSyntax call } =>
                    IsPlanArgument(call, argument) && IsPlanPosition(call),
                MemberAccessExpressionSyntax member
                    when member.Expression == node
                        && member.Parent is InvocationExpressionSyntax call
                        && call.Expression == member => IsPlanReceiver(call) && IsPlanPosition(call),
                _ => false
            };
            _planPositions.Add(node, isPlan);
        }
        return isPlan;
    }

    private bool IsPlanReceiver(InvocationExpressionSyntax call)
        => GetMethod(call) is { ReducedFrom: { Parameters.Length: > 0 } definition } method
        && (
            IsFrameworkOperation(method)
            || definition.OriginalDefinition.Parameters[0].Type.IsDefinition(symbols.Step) && IsFactory(method));

    private bool IsPlanArgument(ExpressionSyntax call, ArgumentSyntax argument)
    {
        if (GetMethod(call) is not { } method
            || FindParameter(method, argument) is not { } parameter)
        {
            return false;
        }
        if (call is BaseObjectCreationExpressionSyntax)
        {
            return method.ContainingType.HasAttribute(symbols.StepContractAttribute)
                && parameter.Type.IsDefinition(symbols.Step);
        }
        if (CompositionOperations.IsOkOfStep(method, symbols))
        {
            return true;
        }
        if (!IsFrameworkOperation(method))
        {
            return parameter.Type.IsDefinition(symbols.Step) && IsFactory(method);
        }
        if (parameter.Type.IsDefinition(symbols.Step))
        {
            return true;
        }
        return method.Name switch
        {
            "Then" or "Do" or "OrElse" or "Where" => true,
            "SelectMany" => parameter.Name == "bind",
            "ForEach" or "ParallelForEach" or "Using" => parameter.Name is "body" or "release",
            _ => false
        };
    }

    private bool IsFrameworkOperation(IMethodSymbol method)
        => (
            method.ContainingType.IsDefinition(symbols.Flow)
            || method.ContainingType.IsDefinition(symbols.StepExtensions))
        && CompositionOperationTable.Find(method.Name) is not null;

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

    private static IParameterSymbol? FindParameter(IMethodSymbol method, ArgumentSyntax argument)
    {
        // Match named arguments before using the ordinal. The original definition distinguishes 'T' from 'IStep<T>'.
        var original = (method.ReducedFrom ?? method).OriginalDefinition;
        if (argument.NameColon is { Name.Identifier.ValueText: var name })
        {
            return original.Parameters.FirstOrDefault(parameter => parameter.Name == name);
        }
        var index = ((ArgumentListSyntax)argument.Parent!).Arguments.IndexOf(argument);
        if (method.ReducedFrom is not null)
        {
            index++;
        }
        return index >= 0 && index < original.Parameters.Length ? original.Parameters[index] : null;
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
                when GetMethod(call) is { } method
                    && (
                        CompositionOperations.IsOkOfStep(method, symbols)
                        || method.Name == "Choice" && method.ContainingType.IsDefinition(symbols.Flow)) => call,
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
