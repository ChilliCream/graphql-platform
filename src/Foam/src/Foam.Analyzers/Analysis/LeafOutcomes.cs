using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Finds the expressions that can leave a method as its result.
/// </summary>
internal sealed class LeafOutcomes(SemanticModel model, KnownTypeSymbols symbols, CancellationToken cancellationToken)
{
    private enum BindingPhase
    {
        Provisional,
        Final
    }

    /// <summary>
    /// Reports whether the authored signature returns an outcome, rather than a plain value.
    /// </summary>
    public static bool ReturnsOutcome(ITypeSymbol type, KnownTypeSymbols symbols)
    {
        if (ExecutionMethod.TaskKind(type) != ExecutionMethodKind.Sync
            && type is INamedTypeSymbol { Arity: 1 } task)
        {
            type = task.TypeArguments[0];
        }
        return type.IsDefinition(symbols.Result);
    }

    internal static bool IsPrivateResultMethod(IMethodSymbol method, INamedTypeSymbol? owner, KnownTypeSymbols symbols)
        => owner is { IsRecord: true }
        && method.MethodKind == MethodKind.Ordinary
        && method.DeclaredAccessibility == Accessibility.Private
        && method.OriginalDefinition.ReturnType.IsDefinition(symbols.Result)
        && SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, owner.OriginalDefinition);

    public static bool IsFlowCall(SymbolInfo info, KnownTypeSymbols symbols)
    {
        // A generated factory in the argument may prevent binding the invocation yet.
        return info.Symbol is { } selected
            ? IsFlowMethod(selected)
            : info.CandidateSymbols.Length > 0 && info.CandidateSymbols.All(IsFlowMethod);

        bool IsFlowMethod(ISymbol symbol)
            => symbol is IMethodSymbol method && method.ContainingType.IsDefinition(symbols.Flow);
    }

    public List<OutcomeSite> ReadResultProvisional(MethodDeclarationSyntax syntax, Action<SyntaxTree>? addDependency)
        => ReadResult(syntax, BindingPhase.Provisional, addDependency);

    public List<OutcomeSite> ReadResultBound(MethodDeclarationSyntax syntax)
        => ReadResult(syntax, BindingPhase.Final, addDependency: null);

    public List<ExpressionSyntax> ReadBound(
        MethodDeclarationSyntax syntax,
        bool droppingResult = false,
        bool noValue = false)
        => Read(syntax, model, BindingPhase.Final, droppingResult, noValue, unwrapCastsAndSuppressions: false);

    // A generated instance method can replace an extension that binds successfully in the first pass.
    public bool MayChangeBinding(ExpressionSyntax outcome)
        => model.GetTypeInfo(outcome, cancellationToken).Type is { TypeKind: TypeKind.Error }
        || outcome
            .DescendantNodesAndSelf(static node => node is not AnonymousFunctionExpressionSyntax)
            .OfType<InvocationExpressionSyntax>()
            .Any(call =>
                model.GetSymbolInfo(call, cancellationToken).Symbol switch
                {
                    null => true,
                    IMethodSymbol { ReducedFrom: not null, ReceiverType: { } receiver } => HasPartialReceiver(
                        call,
                        receiver),
                    _ => false
                }
            );

    private bool HasPartialReceiver(InvocationExpressionSyntax call, ITypeSymbol receiver)
    {
        var type = call.Expression is MemberAccessExpressionSyntax access
            ? model.GetTypeInfo(access.Expression, cancellationToken).Type ?? receiver
            : receiver;
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (HasPartialDeclaration(current))
            {
                return true;
            }
        }
        return type.AllInterfaces.Any(HasPartialDeclaration);

        bool HasPartialDeclaration(ITypeSymbol candidate)
            => candidate.DeclaringSyntaxReferences.Any(reference =>
                reference.GetSyntax(cancellationToken) is TypeDeclarationSyntax declaration
                && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
            );
    }

    private List<OutcomeSite> ReadResult(
        MethodDeclarationSyntax syntax,
        BindingPhase phase,
        Action<SyntaxTree>? addDependency)
    {
        var outcomes = new List<OutcomeSite>();
        INamedTypeSymbol? owner = null;
        HashSet<IMethodSymbol>? visited = null;
        Stack<(MethodDeclarationSyntax, SemanticModel, InvocationExpressionSyntax)>? pending = null;
        Dictionary<SyntaxTree, SemanticModel>? models = null;
        ReadMethod(syntax, model, forwardingCall: null);
        while (pending is { Count: > 0 })
        {
            var (declaration, currentModel, call) = pending.Pop();
            ReadMethod(declaration, currentModel, call);
        }
        return outcomes;

        void ReadMethod(
            MethodDeclarationSyntax declaration,
            SemanticModel currentModel,
            InvocationExpressionSyntax? forwardingCall)
        {
            foreach (
                var expression in Read(
                    declaration,
                    currentModel,
                    phase,
                    droppingResult: false,
                    noValue: false,
                    unwrapCastsAndSuppressions: true))
            {
                var call = expression as InvocationExpressionSyntax;
                var binding = call is null ? default : currentModel.GetSymbolInfo(call, cancellationToken);
                var target = binding.Symbol;
                if (call is not null
                    && phase == BindingPhase.Provisional
                    && target is null
                    && binding.CandidateSymbols.Length == 1)
                {
                    target = binding.CandidateSymbols[0];
                }
                if (call is not null
                    && target is IMethodSymbol selected
                    && IsPrivateResultMethod(
                        selected,
                        owner ??= model.GetDeclaredSymbol(syntax, cancellationToken)?.ContainingType,
                        symbols)
                    && Schedule(selected.OriginalDefinition, call))
                {
                    continue;
                }
                outcomes.Add(new(expression, declaration, currentModel, binding, forwardingCall));
            }
        }

        bool Schedule(IMethodSymbol method, InvocationExpressionSyntax call)
        {
            method = method.PartialImplementationPart ?? method;
            if (visited?.Contains(method) == true)
            {
                return true;
            }
            if (method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken)
                    is not MethodDeclarationSyntax declaration
                || declaration is not ({ Body: not null } or { ExpressionBody: not null }))
            {
                return false;
            }

            var tree = declaration.SyntaxTree;
            if (tree == syntax.SyntaxTree && declaration.Span == syntax.Span)
            {
                return true;
            }

            var currentModel = model;
            if (tree != model.SyntaxTree)
            {
                models ??= [];
                if (!models.TryGetValue(tree, out var helperModel))
                {
                    helperModel = model.Compilation.GetSemanticModel(tree);
                    models.Add(tree, helperModel);
                    addDependency?.Invoke(tree);
                }
                currentModel = helperModel;
            }
            if (FailingPattern.Find(currentModel, declaration, cancellationToken) is not null)
            {
                return false;
            }

            (visited ??= [with(SymbolEqualityComparer.Default)]).Add(method);
            (pending ??= new()).Push((declaration, currentModel, call));
            return true;
        }
    }

    private List<ExpressionSyntax> Read(
        MethodDeclarationSyntax syntax,
        SemanticModel currentModel,
        BindingPhase phase,
        bool droppingResult,
        bool noValue,
        bool unwrapCastsAndSuppressions)
    {
        var outcomes = new List<ExpressionSyntax>();
        if (syntax.ExpressionBody is { } expression)
        {
            Collect(expression.Expression);
        }
        else if (syntax.Body is { } body)
        {
            foreach (
                var node in body.DescendantNodes(static n =>
                    n is not (ExpressionSyntax or LocalFunctionStatementSyntax)
                ))
            {
                if (node is ReturnStatementSyntax { Expression: { } result })
                {
                    Collect(result);
                }
            }
        }
        return outcomes;

        void Collect(ExpressionSyntax expression)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outcome = SymbolExtensions.Unwrap(expression);
            switch (outcome)
            {
                case ThrowExpressionSyntax:
                    return;
                case AssignmentExpressionSyntax when noValue:
                    return;
                case PostfixUnaryExpressionSyntax suppression
                    when unwrapCastsAndSuppressions && suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    Collect(suppression.Operand);
                    return;
                case CastExpressionSyntax cast
                    when unwrapCastsAndSuppressions
                        && currentModel.GetTypeInfo(cast.Type, cancellationToken).Type is { } target
                        && target.IsDefinition(symbols.Result)
                        && currentModel.ClassifyConversion(cast.Expression, target).IsIdentity:
                    Collect(cast.Expression);
                    return;
                case BaseObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 1 } creation
                    when noValue
                        && SymbolEqualityComparer.Default.Equals(
                            currentModel.GetTypeInfo(creation, cancellationToken).Type,
                            symbols.ValueTask):
                    Collect(creation.ArgumentList.Arguments[0].Expression);
                    return;
                case ConditionalExpressionSyntax choice:
                    Collect(choice.WhenTrue);
                    Collect(choice.WhenFalse);
                    return;
                case SwitchExpressionSyntax match:
                    foreach (var arm in match.Arms)
                    {
                        Collect(arm.Expression);
                    }
                    return;
                case BinaryExpressionSyntax choice when droppingResult && choice.IsKind(SyntaxKind.CoalesceExpression):
                    // A nullable result on the left can give the whole expression a result type.
                    outcomes.Add(choice);
                    Collect(choice.Left);
                    Collect(choice.Right);
                    return;
                case CastExpressionSyntax cast when droppingResult && IsWideningCast(cast):
                    Collect(cast.Expression);
                    return;
                case AwaitExpressionSyntax awaited
                    when droppingResult
                        && SymbolExtensions.Unwrap(awaited.Expression) is InvocationExpressionSyntax factory
                        && IsTaskResultFactory(currentModel, factory, phase):
                    Collect(factory.ArgumentList.Arguments[0].Expression);
                    return;
                case InvocationExpressionSyntax call when IsTaskResultFactory(currentModel, call, phase):
                    Collect(call.ArgumentList.Arguments[0].Expression);
                    return;
                default:
                    outcomes.Add(outcome);
                    return;
            }
        }
    }

    public bool IsWideningCast(CastExpressionSyntax cast)
        => model.GetTypeInfo(cast.Type, cancellationToken).Type is { } target
        && model.ClassifyConversion(cast.Expression, target) is { IsImplicit: true } conversion
        && (conversion.IsBoxing || conversion.IsReference);

    internal readonly record struct OutcomeSite(
        ExpressionSyntax Expression,
        MethodDeclarationSyntax Declaration,
        SemanticModel Model,
        SymbolInfo Binding,
        InvocationExpressionSyntax? ForwardingCall);

    private bool IsTaskResultFactory(SemanticModel currentModel, InvocationExpressionSyntax call, BindingPhase phase)
    {
        if (call.ArgumentList.Arguments.Count != 1
            || SymbolExtensions.NameOf(call.Expression) != "FromResult")
        {
            return false;
        }
        if (IsFrameworkFactory(currentModel.GetSymbolInfo(call, cancellationToken).Symbol))
        {
            return true;
        }

        // Generated factories in the argument can change overload resolution. The
        // member group includes framework overloads that Roslyn cannot select yet.
        if (phase == BindingPhase.Provisional)
        {
            foreach (var candidate in currentModel.GetMemberGroup(call.Expression, cancellationToken))
            {
                if (IsFrameworkFactory(candidate))
                {
                    return true;
                }
            }
        }
        return false;

        bool IsFrameworkFactory(ISymbol? symbol)
        {
            if (symbol
                is not IMethodSymbol
                {
                    Name: "FromResult",
                    IsStatic: true,
                    Arity: 1,
                    Parameters.Length: 1,
                    ContainingType: { } type
                })
            {
                return false;
            }

            return SymbolEqualityComparer.Default.Equals(type, symbols.Task)
                || SymbolEqualityComparer.Default.Equals(type, symbols.ValueTask);
        }
    }
}
