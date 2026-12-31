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
        string? openErrorType = null;
        foreach (var outcome in new LeafOutcomes(model, symbols, cancellationToken).ReadProvisional(method))
        {
            // A parameter named Error hides Flow.Error, so a call named Error counts even when it does not bind to it.
            canFail |=
                outcome is InvocationExpressionSyntax failure && SymbolExtensions.NameOf(failure.Expression) == "Error";
            var type =
                outcome is InvocationExpressionSyntax error && IsFlowCall(error, "Error")
                    ? SymbolExtensions.FindFailureType(model, error, cancellationToken)
                    : null;
            if (type is not null && SymbolExtensions.HasOpenType(type))
            {
                // The annotation is the null state of the argument, which the author did not write.
                openErrorType ??= type.WithNullableAnnotation(NullableAnnotation.None)
                    .ToDisplayString(SymbolExtensions.s_nestedTypeFormat);
                hasRejectedOutcome = true;
            }
            else if (type is not null && SymbolExtensions.IsConcreteErrorType(type))
            {
                var name = context is null
                    ? type.RuntimeTypeName()
                    : context.WriteType(type, outcome, runtime: true, signature: true);
                if (name is null)
                {
                    break;
                }

                var metadata = ErrorTypeInfo.From(type, model.Compilation);
                if (errors.TryGetValue(name, out var previous))
                {
                    if (!previous.HasSameType(metadata))
                    {
                        context?.ReportErrorNameCollision(outcome, name);
                        break;
                    }
                }
                else
                {
                    errors.Add(name, metadata);
                }
            }
            else if (outcome is not InvocationExpressionSyntax success
                || !IsFlowCall(success, "Ok"))
            {
                hasRejectedOutcome = true;
            }
        }
        return new(new(errors.Keys), new(errors.Values), canFail, hasRejectedOutcome)
        {
            OpenErrorType = openErrorType
        };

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
