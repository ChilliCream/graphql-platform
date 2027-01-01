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
        (string Type, string? Helper, LocationInfo Location)? openError = null;
        var reader = new LeafOutcomes(model, symbols, cancellationToken);
        foreach (var site in reader.ReadResultProvisional(method, context is null ? null : context.AddDependency))
        {
            if (PrivateMethodDiagnostics.ResultTraversal(site) is { } rejection)
            {
                context?.Diagnostics.Add(rejection.Build());
                hasRejectedOutcome = true;
                continue;
            }
            var (outcome, declaration, outcomeModel, binding, _) = site;
            // A parameter named Error hides Flow.Error, so a call named Error counts even when it does not bind to it.
            var nameOfCall = outcome is InvocationExpressionSyntax call
                ? SymbolExtensions.NameOf(call.Expression)
                : null;
            canFail |= nameOfCall == "Error";
            ITypeSymbol? type = null;
            if (nameOfCall == "Error"
                && LeafOutcomes.IsFlowCall(binding, symbols)
                && outcome is InvocationExpressionSyntax error)
            {
                type = SymbolExtensions.FindFailureType(outcomeModel, error, cancellationToken);
            }
            if (type is not null && SymbolExtensions.HasOpenType(type))
            {
                // The annotation is the null state of the argument, which the author did not write.
                openError ??= (
                    type.WithNullableAnnotation(NullableAnnotation.None)
                        .ToDisplayString(SymbolExtensions.s_nestedTypeFormat),
                    declaration == method ? null : declaration.Identifier.ValueText,
                    LocationInfo.At(outcome.GetLocation()));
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
            else if (nameOfCall != "Ok" || !LeafOutcomes.IsFlowCall(binding, symbols))
            {
                hasRejectedOutcome = true;
            }
        }
        return new(new(errors.Keys), new(errors.Values), canFail, hasRejectedOutcome) { OpenError = openError };
    }
}
