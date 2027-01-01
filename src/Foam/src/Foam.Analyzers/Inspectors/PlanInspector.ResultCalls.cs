using Foam.Analyzers.Analysis;
using Foam.Analyzers.Analyzers;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Inspectors;

internal sealed partial class PlanInspector
{
    private Dictionary<
        (SyntaxTree Tree, TextSpan Span),
        (EquatableArray<ErrorTypeInfo> Errors, bool HasRejectedOutcome, bool HasOpenErrors)
    >? _resultContracts;

    private ResultCallOperationInfo? ReadResultCall(InvocationExpressionSyntax call)
    {
        if (SymbolExtensions.NameOf(call.Expression) is not { } name
            || !Owner
                .GetMembers(name)
                .OfType<IMethodSymbol>()
                .Any(method => PrivateResultMethods.IsCandidate(method, Owner, Symbols)))
        {
            return null;
        }

        var model = Model;
        var symbols = Symbols;
        var owner = Owner;
        var binding = Model.GetSymbolInfo(call, CancellationToken);
        var method = binding.Symbol as IMethodSymbol;
        if (binding.Symbol is null)
        {
            method = overloads.BindInvocation(call, CancellationToken);
            if (method is not null)
            {
                var compilation = overloads.CompilationWithFactories;
                model = compilation.GetSemanticModel(call.SyntaxTree);
                symbols = KnownTypeSymbols.GetOrCreate(compilation);
                owner = model.GetEnclosingSymbol(call.SpanStart, CancellationToken)?.ContainingType;
            }
        }

        if (method is not { ReturnType: INamedTypeSymbol { Arity: 1 } result }
            || !PrivateResultMethods.IsCandidate(method, owner, symbols))
        {
            return null;
        }

        if (model != Model)
        {
            overloads.MarkRecoveredCall(call);
        }

        var (errors, hasRejectedOutcome, hasOpenErrors) = ReadResultContract(method);
        var value = result.TypeArguments[0];
        var names = GeneratedTypeNames.For(model.Compilation);
        return new(
            At(call),
            names.Format(result),
            names.Format(value),
            FlowTypeInspector.Read(model.Compilation, value, owner),
            errors)
        {
            ExpressionOperands = OperandInspector.ReadCall(call, _methodStart),
            HasRejectedOutcome = hasRejectedOutcome,
            HasOpenOutcomeErrors = hasOpenErrors
        };
    }

    private (EquatableArray<ErrorTypeInfo> Errors, bool HasRejectedOutcome, bool HasOpenErrors) ReadResultContract(
        IMethodSymbol method)
    {
        if (PrivateResultMethods.FindBody(method, CancellationToken) is not { } declaration)
        {
            return (default, true, false);
        }

        var tree = declaration.SyntaxTree;
        var key = (tree, declaration.Span);
        var contracts = _resultContracts ??= [];
        if (contracts.TryGetValue(key, out var contract))
        {
            return contract;
        }

        if (tree != Model.SyntaxTree)
        {
            context.AddDependency(tree);
        }

        var readerModel = tree == Model.SyntaxTree ? Model : Model.Compilation.GetSemanticModel(tree);
        if (FailingPattern.Find(readerModel, declaration, CancellationToken) is not null)
        {
            contracts.Add(key, contract = (default, true, false));
            return contract;
        }

        var errors = new HashSet<ErrorTypeInfo>();
        var hasRejectedOutcome = false;
        var hasOpenErrors = false;
        var flow = Symbols.FindFlowIn(Symbols.StepMarker!.ContainingAssembly);
        var reader = new LeafOutcomes(readerModel, Symbols, CancellationToken);
        foreach (var site in reader.ReadResultProvisional(declaration, context.AddDependency))
        {
            var outcome = BoundLeafOutcomes.Classify(site, flow);
            if (outcome is { Kind: BoundLeafOutcomes.OutcomeKind.Valid, Method: { Name: "Ok", Arity: < 2 } })
            {
                continue;
            }

            ITypeSymbol? error = null;
            if (outcome is { Kind: BoundLeafOutcomes.OutcomeKind.Valid, Method.Name: "Error" })
            {
                error = outcome.Method.TypeArguments[0];
            }
            else if (site.Binding.Symbol is null
                && site.Expression is InvocationExpressionSyntax call
                && LeafOutcomes.IsFlowCall(site.Binding, Symbols))
            {
                var name = SymbolExtensions.NameOf(call.Expression);
                if (name == "Ok")
                {
                    continue;
                }

                if (name == "Error")
                {
                    error = SymbolExtensions.FindFailureType(site.Model, call, CancellationToken);
                    if (error is null or { TypeKind: TypeKind.Error })
                    {
                        hasOpenErrors = true;
                        continue;
                    }
                }
            }

            if (error is not null && FindContractErrorName(error) is not null)
            {
                errors.Add(ErrorTypeInfo.From(error, Model.Compilation));
            }
            else
            {
                hasRejectedOutcome = true;
            }
        }

        contract = (
            new(errors.OrderBy(static error => error.Name, StringComparer.Ordinal)),
            hasRejectedOutcome,
            hasOpenErrors);
        contracts.Add(key, contract);
        return contract;
    }
}
