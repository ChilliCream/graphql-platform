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
/// Shares the final leaf binding among the analyzers that check the outcome and its payload.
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
        AttributeData contract,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
        => Read(
            model,
            syntax,
            symbols.FindFlowIn(contract.AttributeClass!.ContainingAssembly),
            symbols,
            cancellationToken);

    public static ImmutableArray<Outcome> Read(
        SyntaxNodeAnalysisContext context,
        LambdaExpressionSyntax lambda,
        KnownTypeSymbols symbols)
        => Read(
            context.SemanticModel,
            lambda,
            symbols.FindFlowIn(symbols.StepMarker!.ContainingAssembly),
            symbols,
            context.CancellationToken);

    private static ImmutableArray<Outcome> Read(
        SemanticModel model,
        SyntaxNode syntax,
        INamedTypeSymbol? flow,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        var entries = s_cache.GetValue(model.Compilation, static _ => new());
        return entries
            .GetOrAdd((syntax.SyntaxTree, syntax.Span), static _ => new())
            .Read(model, syntax, flow, symbols, cancellationToken);
    }

    internal enum OutcomeKind
    {
        Unclear,
        Foreign,
        NonConcreteError,
        Valid
    }

    internal readonly record struct Outcome(ExpressionSyntax Expression, IMethodSymbol? Method, OutcomeKind Kind);

    private sealed class Entry
    {
        private readonly object _sync = new();
        private ImmutableArray<Outcome> _outcomes;

        public ImmutableArray<Outcome> Read(
            SemanticModel model,
            SyntaxNode syntax,
            INamedTypeSymbol? flow,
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

                var reader = new LeafOutcomes(model, symbols, cancellationToken);
                var outcomes =
                    syntax is LambdaExpressionSyntax lambda ? reader.ReadBound(lambda)
                    : FailingPattern.Find(model, (MethodDeclarationSyntax)syntax, cancellationToken) is null
                        ? reader.ReadBound((MethodDeclarationSyntax)syntax) : [];
                var bound = ImmutableArray.CreateBuilder<Outcome>(outcomes.Count);
                foreach (var outcome in outcomes)
                {
                    var method =
                        outcome is InvocationExpressionSyntax call
                        && CompositionOperationTable.Has(
                            SymbolExtensions.NameOf(call.Expression),
                            CompositionOperationFlags.LeafOutcome)
                            ? model.GetSymbolInfo(call, cancellationToken).Symbol as IMethodSymbol
                            : null;
                    var kind =
                        method is null ? OutcomeKind.Unclear
                        : !SymbolEqualityComparer.Default.Equals(method.ContainingType, flow) ? OutcomeKind.Foreign
                        : method.Name == "Error" && !SymbolExtensions.IsConcreteErrorType(method.TypeArguments[0])
                            ? OutcomeKind.NonConcreteError : OutcomeKind.Valid;
                    bound.Add(new(outcome, method, kind));
                }
                // Publish only complete results; a canceled analysis can be retried.
                return _outcomes = bound.MoveToImmutable();
            }
        }
    }
}
