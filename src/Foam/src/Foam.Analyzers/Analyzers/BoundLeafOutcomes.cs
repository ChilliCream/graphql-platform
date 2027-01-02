using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Shares outcome classification and caches the final binding used to check returns and payloads.
/// </summary>
internal static class BoundLeafOutcomes
{
    private static readonly ConditionalWeakTable<
        Compilation,
        ConcurrentDictionary<(SyntaxTree, TextSpan), Entry>
    > s_cache = new();

    public static ImmutableArray<Outcome> Read(
        SyntaxNodeAnalysisContext context,
        AttributeData contract,
        KnownTypeSymbols symbols)
        => Read(
            context.SemanticModel,
            (MethodDeclarationSyntax)context.Node,
            contract,
            symbols,
            context.CancellationToken);

    public static ImmutableArray<Outcome> Read(
        SemanticModel model,
        MethodDeclarationSyntax syntax,
        AttributeData? contract,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        var entries = s_cache.GetValue(model.Compilation, static _ => new());
        return entries
            .GetOrAdd((syntax.SyntaxTree, syntax.Span), static _ => new())
            .Read(model, syntax, contract, symbols, cancellationToken);
    }

    public static Outcome Classify(LeafOutcomes.OutcomeSite site, INamedTypeSymbol? flow)
    {
        var method =
            site.Expression is InvocationExpressionSyntax call
            && CompositionOperationTable.Has(
                SymbolExtensions.NameOf(call.Expression),
                CompositionOperationFlags.LeafOutcome)
                ? site.Binding.Symbol as IMethodSymbol
                : null;
        method = method is null ? null : site.TypeArguments?.Apply(method) ?? method;
        var kind =
            site.UnboundResultCall is not null || site.RecursiveConstruction is not null || site.TraversalLimit
                ? OutcomeKind.RejectedTraversal
            : method is null ? OutcomeKind.Unclear
            : !SymbolEqualityComparer.Default.Equals(method.ContainingType, flow) ? OutcomeKind.Foreign
            : method.Name == "Error" && !SymbolExtensions.IsConcreteErrorType(method.TypeArguments[0])
                ? OutcomeKind.NonConcreteError : OutcomeKind.Valid;
        return new(site, method, kind);
    }

    internal enum OutcomeKind
    {
        Unclear,
        Foreign,
        NonConcreteError,
        UnverifiedHelperError,
        RejectedTraversal,
        Valid
    }

    internal readonly record struct Outcome(LeafOutcomes.OutcomeSite Site, IMethodSymbol? Method, OutcomeKind Kind)
    {
        public ExpressionSyntax Expression => Site.Expression;
    }

    private sealed class Entry
    {
        private readonly object _sync = new();
        private ImmutableArray<Outcome> _outcomes;

        public ImmutableArray<Outcome> Read(
            SemanticModel model,
            MethodDeclarationSyntax syntax,
            AttributeData? contract,
            KnownTypeSymbols symbols,
            CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_outcomes.IsDefault)
                {
                    return _outcomes;
                }

                if (model.SyntaxTree != syntax.SyntaxTree)
                {
                    model = model.Compilation.GetSemanticModel(syntax.SyntaxTree);
                }

                if (contract is null
                    && FailingPattern.Find(model, syntax, cancellationToken) is { } pattern)
                {
                    var site =
                        pattern.FirstAncestorOrSelf<ExpressionSyntax>()
                        ?? pattern.FirstAncestorOrSelf<SwitchStatementSyntax>()!.Expression;
                    return _outcomes = [new(new(site, syntax, model, default, null), null, OutcomeKind.Unclear)];
                }

                var assembly = contract?.AttributeClass?.ContainingAssembly ?? symbols.StepMarker!.ContainingAssembly;
                var flow = symbols.FindFlowIn(assembly);
                var outcomes = new LeafOutcomes(model, symbols, cancellationToken).ReadResultBound(syntax);
                var bound = ImmutableArray.CreateBuilder<Outcome>(outcomes.Count);
                foreach (var site in outcomes)
                {
                    var outcome = Classify(site, flow);
                    if (site.ForwardingCall is not null)
                    {
                        outcome = outcome.Kind switch
                        {
                            OutcomeKind.Foreign => outcome with { Kind = OutcomeKind.Unclear },
                            OutcomeKind.Valid
                                when contract is not null
                                    && outcome.Method is { Name: "Error" } method
                                    && !ContainsError(contract.ConstructorArguments[0], method.TypeArguments[0]) =>
                                outcome with { Kind = OutcomeKind.UnverifiedHelperError },
                            _ => outcome
                        };
                    }
                    bound.Add(outcome);
                }
                // Publish only complete results; a canceled analysis can be retried.
                return _outcomes = bound.MoveToImmutable();
            }
        }

        private static bool ContainsError(TypedConstant contractErrors, ITypeSymbol error)
            => contractErrors.Values.Any(item =>
                item.Value is ITypeSymbol declared && SymbolExtensions.HaveSameRuntimeErrorType(error, declared)
            );
    }
}
