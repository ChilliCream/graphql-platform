using Foam.Analyzers.Analysis;
using Foam.Analyzers.Analyzers;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Binding;

/// <summary>
/// Binds calls against the step interfaces and factories that generation will add.
/// </summary>
internal sealed class OverloadBinder(CSharpCompilation compilation, FactoryDeclarations? declarations)
{
    private readonly Dictionary<(SyntaxTree Tree, int Start), bool> _canBindMethods = [];
    private CSharpCompilation? _compilation;
    private SemanticModel? _model;

    /// <summary>
    /// Gets whether a call asked for the factories before they were declared. Its file has to be inspected again.
    /// </summary>
    public bool NeedsDeclarations { get; private set; }

    public HashSet<int>? RecoveredMethods { get; private set; }

    public CSharpCompilation CompilationWithFactories
        => _compilation ??= compilation.AddSyntaxTrees(declarations!.Tree);

    public void MarkRecoveredCall(ExpressionSyntax call)
    {
        if (call.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } method)
        {
            (RecoveredMethods ??= []).Add(method.SpanStart);
            NeedsDeclarations |= declarations is null;
        }
    }

    public PatternSyntax? FindFailingPattern(MethodDeclarationSyntax method, CancellationToken cancellationToken)
        => declarations is null ? null : FailingPattern.Find(GetModel(method)!, method, cancellationToken);

    /// <summary>
    /// Reads the factory that C# picks, or the tied ones. Both are empty when C# binds the call to something else.
    /// </summary>
    public (IMethodSymbol? Selected, EquatableArray<StepIdentityInfo> Tied) Bind(
        ExpressionSyntax expression,
        CancellationToken cancellationToken)
    {
        if (GetModel(expression) is not { } model)
        {
            return default;
        }

        var info = model.GetSymbolInfo(expression, cancellationToken);
        if (info.Symbol is not null)
        {
            return (IsFactory(info.Symbol) ? (IMethodSymbol)info.Symbol : null, default);
        }

        var candidates = info.CandidateSymbols.Where(IsFactory).Cast<IMethodSymbol>().ToArray();
        // For a method group, C# reports only that it cannot infer the types of the operation around it.
        var tie = expression is InvocationExpressionSyntax ? "CS0121" : "CS0411";
        var isTie =
            info.CandidateReason is CandidateReason.LateBound or CandidateReason.Ambiguous
            || candidates.Length > 1
                && expression.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { Expression: var called }
                && model
                    .GetDiagnostics(
                        (called as MemberAccessExpressionSyntax)?.Name.Span ?? called.Span,
                        cancellationToken)
                    .Any(diagnostic => diagnostic.Id == tie);
        return isTie
            ? (null, new(candidates.Select(static item => ((INamedTypeSymbol)item.ReturnType).GetStepIdentity())))
            // C# reports the arguments. Any candidate keeps the plan readable.
            : (candidates.FirstOrDefault(), default);
    }

    /// <summary>
    /// Reads the member or the helper method that C# picks for the call instead of a factory. None when C# picks a
    /// factory or reports an error of its own.
    /// </summary>
    public ISymbol? BindOther(ExpressionSyntax expression, CancellationToken cancellationToken)
    {
        if (Bind(expression, cancellationToken) is not { Selected: null, Tied.Count: 0 } || _model is null)
        {
            return null;
        }

        // A call of a delegate binds to its Invoke method, which has the name of nothing in the source.
        var target = expression is InvocationExpressionSyntax call ? call.Expression : expression;
        return _model.GetSymbolInfo(target, cancellationToken).Symbol;
    }

    public IMethodSymbol? BindInvocation(InvocationExpressionSyntax call, CancellationToken cancellationToken)
        => BindMethod(call, cancellationToken);

    public IMethodSymbol? BindMethod(ExpressionSyntax expression, CancellationToken cancellationToken)
        => GetMethodModel(expression, cancellationToken)?.GetSymbolInfo(expression, cancellationToken).Symbol
        as IMethodSymbol;

    private SemanticModel? GetMethodModel(ExpressionSyntax expression, CancellationToken cancellationToken)
    {
        if (GetModel(expression) is not { } model)
        {
            return null;
        }
        if (expression.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } method)
        {
            var key = (model.SyntaxTree, method.SpanStart);
            if (!_canBindMethods.TryGetValue(key, out var canBind))
            {
                // Adding factories can give a pattern the input type that makes nullable analysis fail.
                canBind = FailingPattern.Find(model, method, cancellationToken) is null;
                _canBindMethods.Add(key, canBind);
            }
            if (!canBind)
            {
                return null;
            }
        }
        return model;
    }

    public bool BindsFactory(ExpressionSyntax call, CancellationToken cancellationToken)
        => GetModel(call)?.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol selected
        && IsFactory(selected);

    /// <summary>
    /// Checks whether C# reports a type used as a value after adding the generated factory declarations.
    /// </summary>
    public bool ReportsTypeUsedAsValue(MemberAccessExpressionSyntax expression, CancellationToken cancellationToken)
        => GetModel(expression) is { } model
        && model
            .GetDiagnostics(expression.Span, cancellationToken)
            .Any(diagnostic =>
                diagnostic.Id == "CS0119"
                && diagnostic.Severity == DiagnosticSeverity.Error
                && diagnostic.Location.SourceSpan == expression.Span
            );

    /// <summary>
    /// Reads the argument's type before conversion, provided C# binds the call and the type can be named.
    /// </summary>
    public string? ReadBoundArgumentType(
        ExpressionSyntax call,
        ExpressionSyntax argument,
        CancellationToken cancellationToken)
    {
        if (GetModel(call) is not { } model
            || model.GetSymbolInfo(call, cancellationToken).Symbol is not IMethodSymbol
            || model.GetTypeInfo(argument, cancellationToken).Type is not { TypeKind: not TypeKind.Error } type
            || !PlanNodeSemanticInspector.CanNameHere(model, type, call.SpanStart))
        {
            return null;
        }

        return GeneratedTypeNames.For(model.Compilation).Write(type, out _, out _);
    }

    public bool RunsSelectedStep(SelectClauseSyntax select, CancellationToken cancellationToken)
        => GetModel(select.Expression) is { } model
        && CompositionOperations.RunsSelectedStep(
            model,
            select,
            KnownTypeSymbols.GetOrCreate(model.Compilation),
            cancellationToken);

    public bool IsLocal(IMethodSymbol factory)
        => SymbolEqualityComparer.Default.Equals(factory.ContainingAssembly, _compilation!.Assembly);

    public SemanticModel? GetModel(SyntaxNode node)
    {
        if (declarations is null)
        {
            NeedsDeclarations = true;
            return null;
        }

        if (_model?.SyntaxTree != node.SyntaxTree)
        {
            _model = CompilationWithFactories.GetSemanticModel(node.SyntaxTree);
        }
        return _model;
    }

    private bool IsFactory(ISymbol symbol)
        => symbol is IMethodSymbol method
        && (
            IsLocal(method)
                ? method.OriginalDefinition.DeclaringSyntaxReferences.Any(reference =>
                    reference.SyntaxTree == declarations!.Tree
                )
                : method.HasAttribute(KnownTypeSymbols.GetOrCreate(_compilation!).StepFactoryAttribute));
}
