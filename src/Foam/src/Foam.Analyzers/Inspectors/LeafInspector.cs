using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Inspectors;

internal sealed class LeafInspector : ISyntaxInspector
{
    public static LeafInspector Instance { get; } = new();

    private LeafInspector() { }

    public bool TryHandle(
        KnownTypeSymbols symbols,
        SyntaxNode node,
        SemanticModel model,
        CancellationToken cancellationToken,
        out SyntaxInfo? info)
    {
        if (node is not MethodDeclarationSyntax method)
        {
            info = null;
            return false;
        }

        info = Read(symbols, method, model, cancellationToken);
        return true;
    }

    internal static LeafSyntaxInfo Read(
        KnownTypeSymbols symbols,
        MethodDeclarationSyntax method,
        SemanticModel model,
        CancellationToken cancellationToken,
        InspectionContext? context = null)
    {
        if (FailingPattern.Find(model, method, cancellationToken) is not null)
        {
            return new(default, default, CanFail: false, HasRejectedOutcome: true);
        }

        var errors = new SortedDictionary<string, ErrorTypeInfo>(StringComparer.Ordinal);
        var canFail = false;
        var hasRejectedOutcome = false;
        foreach (var outcome in new LeafOutcomes(model, symbols, cancellationToken).ReadProvisional(method))
        {
            // A parameter named Error hides Flow.Error, so a call named Error counts even when it does not bind to it.
            canFail |=
                outcome is InvocationExpressionSyntax failure && SymbolExtensions.NameOf(failure.Expression) == "Error";
            if (outcome is InvocationExpressionSyntax call
                && IsFlowCall(call, "Error")
                && SymbolExtensions.FindFailureType(model, call, cancellationToken) is { } type
                && SymbolExtensions.IsConcreteErrorType(type))
            {
                var error = context is null
                    ? type.RuntimeTypeName()
                    : context.WriteType(type, call, runtime: true, signature: true);
                if (error is not null && !errors.ContainsKey(error))
                {
                    errors.Add(error, ErrorTypeInfo.From(type, model.Compilation));
                }
                if (error is null)
                {
                    break;
                }
            }
            else if (outcome is not InvocationExpressionSyntax success
                || !IsFlowCall(success, "Ok"))
            {
                hasRejectedOutcome = true;
            }
        }
        return new(new(errors.Keys), new(errors.Values), canFail, hasRejectedOutcome);

        bool IsFlowCall(InvocationExpressionSyntax call, string name)
        {
            if (SymbolExtensions.NameOf(call.Expression) != name)
            {
                return false;
            }

            var info = model.GetSymbolInfo(call, cancellationToken);
            // A generated factory in the argument may prevent binding the invocation yet.
            if (info.Symbol is { } selected)
            {
                return IsFlowMethod(selected);
            }
            var candidates = info.CandidateSymbols;
            return candidates.Length > 0 && candidates.All(IsFlowMethod);
        }

        bool IsFlowMethod(ISymbol symbol)
            => symbol is IMethodSymbol method && method.ContainingType.IsDefinition(symbols.Flow);
    }
}
