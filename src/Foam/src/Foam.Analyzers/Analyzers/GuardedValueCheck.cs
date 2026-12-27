using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks creations in copied values without treating the step operands of a plan as data.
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
    private HashSet<TextSpan>? _reported;

    public IMethodSymbol? GetMethod(ExpressionSyntax expression) => ReadBinding(expression).Symbol as IMethodSymbol;

    public void Check(ExpressionSyntax expression, IMethodSymbol? method = null)
    {
        var step = expression switch
        {
            InvocationExpressionSyntax when method is not null && IsFactory(method) => method.ReturnType,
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
        if (step is not INamedTypeSymbol named || !named.HasAttribute(symbols.StepAttribute))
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
        if (factories.HasCompilerErrorBefore(context.Node) || HasDedicatedError(expression, use))
        {
            return;
        }

        var conditions = string.Join(
            ", ",
            requirements.Select(static requirement => $"'{requirement.Condition}'").Distinct());
        var owner = context.ContainingSymbol!.ContainingType;
        context.ReportDiagnostic(
            FoamDiagnosticBuilder
                .Create(Errors.UnexecutedStep, expression.GetLocation())
                .Step(owner.TypeName())
                .What($"'{expression}' creates an unexecuted step in '{owner}'.")
                .Found($"The step requires {conditions}. Foam cannot check a step's conditions inside a value.")
                .Guide("Run the step with 'from' or 'Then' and pass on its returned value instead.")
                .BuildDiagnostic());
        for (var site = expression; site is not null; site = FindEnclosingResult(site))
        {
            (_reported ??= []).Add(site.Span);
        }
    }

    public void RecordProjection(Diagnostic diagnostic) => (_projections ??= []).Add(diagnostic);

    public void ReportProjections()
    {
        if (_projections is not { } projections)
        {
            return;
        }
        foreach (var diagnostic in projections)
        {
            if (_reported?.Contains(diagnostic.Location.SourceSpan) is not true)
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
        return method is not null && IsFactory(method) ? method.ReturnType : null;
    }

    private bool IsFactory(IMethodSymbol method)
        => CompositionFactoryCheck.IsFactory(method, context.Compilation, symbols);

    private bool IsPlanPosition(SyntaxNode node)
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
                        && context
                            .SemanticModel.GetTypeInfo(cast.Type, context.CancellationToken)
                            .Type.IsDefinition(symbols.Step) => IsPlanPosition(cast),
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

    private bool HasDedicatedError(ExpressionSyntax creation, ExpressionSyntax use)
    {
        var call = use.Parent switch
        {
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
            // An opaque operation on the step itself is already unsafe to compose (FOAM206).
            // An ordinary argument is data, even when the called method returns a step.
            if (CompositionOperations.IsAssumption(method, symbols, context.CancellationToken)
                || CompositionOperations.IsHiddenExecution(context, call, method, marker, symbols)
                || use.Parent is MemberAccessExpressionSyntax or ConditionalAccessExpressionSyntax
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
                when GetMethod(call) is { Name: "Match" } match && match.ContainingType.IsDefinition(symbols.Flow) =>
                call,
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
