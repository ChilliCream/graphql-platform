using Foam.Analyzers.Analysis;
using Foam.Analyzers.Analyzers;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Inspectors;

internal sealed partial class PlanInspector
{
    private Dictionary<
        IMethodSymbol,
        (EquatableArray<ErrorTypeInfo> Errors, bool HasRejectedOutcome, bool HasOpenErrors, DiagnosticInfo? Rejection)
    >? _resultContracts;

    private PlanOperationInfo? ReadResultCall(InvocationExpressionSyntax call)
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
        var candidate = PrivateResultMethods.FindCall(Model, binding, call, Owner, Symbols, CancellationToken);
        if (candidate is null)
        {
            return null;
        }
        if (PrivateResultMethods.NeedsFactoryBinding(Model, binding, call, CancellationToken))
        {
            method = overloads.BindInvocation(call, CancellationToken);
            if (method is null || PrivateResultMethods.HasUnknownArguments(method))
            {
                return RejectHelper(call, PrivateMethodDiagnostics.MissingTypeArguments(call, candidate));
            }
            var compilation = overloads.CompilationWithFactories;
            model = compilation.GetSemanticModel(call.SyntaxTree);
            symbols = KnownTypeSymbols.GetOrCreate(compilation);
            owner = model.GetEnclosingSymbol(call.SpanStart, CancellationToken)?.ContainingType;
        }

        if (method is null || !PrivateResultMethods.IsCandidate(method, owner, symbols))
        {
            return null;
        }

        if (model != Model)
        {
            overloads.MarkRecoveredCall(call);
        }

        if (context.TypeArguments is { } arguments)
        {
            if (arguments.Rebind(model, call.SpanStart, CancellationToken) is { } substitution)
            {
                method = substitution.Apply(method);
            }
            else if (PrivateResultMethods.Rebind(method, model.Compilation, Model, call.SpanStart, CancellationToken)
                is { } original)
            {
                // A closed argument may need an alias declared only at the original private step call.
                // Keep that symbol in the original compilation rather than trying to name it in this file.
                method = arguments.Apply(original);
                model = Model;
                symbols = Symbols;
                owner = Owner;
            }
            else
            {
                return RejectHelper(call, PrivateMethodDiagnostics.MissingTypeArguments(call, method));
            }
        }
        var (errors, hasRejectedOutcome, hasOpenErrors, rejection) = ReadResultContract(method, model, symbols);
        if (rejection is { } issue)
        {
            return RejectHelper(call, issue);
        }
        var result = (INamedTypeSymbol)method.ReturnType;
        var value = result.TypeArguments[0];
        var names = GeneratedTypeNames.For(model.Compilation);
        return new ResultCallOperationInfo(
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

    private (
        EquatableArray<ErrorTypeInfo> Errors,
        bool HasRejectedOutcome,
        bool HasOpenErrors,
        DiagnosticInfo? Rejection) ReadResultContract(
        IMethodSymbol method,
        SemanticModel callModel,
        KnownTypeSymbols symbols)
    {
        if (PrivateResultMethods.FindBody(method, CancellationToken) is not { } declaration)
        {
            return (default, true, false, null);
        }

        var tree = declaration.SyntaxTree;
        var contracts = _resultContracts ??= [with(SymbolEqualityComparer.IncludeNullability)];
        if (contracts.TryGetValue(method, out var contract))
        {
            return contract;
        }

        if (tree != Model.SyntaxTree)
        {
            context.AddDependency(tree);
        }

        var compilation = callModel.Compilation;
        var readerModel = tree == callModel.SyntaxTree ? callModel : compilation.GetSemanticModel(tree);
        if (FailingPattern.Find(readerModel, declaration, CancellationToken) is not null)
        {
            contracts.Add(method, contract = (default, true, false, null));
            return contract;
        }

        var errors = new HashSet<ErrorTypeInfo>();
        var hasRejectedOutcome = false;
        var hasOpenErrors = false;
        var flow = symbols.FindFlowIn(symbols.StepMarker!.ContainingAssembly);
        var reader = new LeafOutcomes(readerModel, symbols, CancellationToken);
        foreach (
            var site in reader.ReadResultProvisional(
                declaration,
                context.AddDependency,
                method,
                deferOpenRecursion: context.IsPrivateTemplate,
                overloads))
        {
            if (PrivateMethodDiagnostics.ResultTraversal(site) is { } issue)
            {
                contracts.Add(method, contract = (default, true, false, issue.Build() with { PrivateBodySite = true }));
                return contract;
            }
            var outcome = BoundLeafOutcomes.Classify(site, flow);
            if (outcome is { Kind: BoundLeafOutcomes.OutcomeKind.Valid, Method: { Name: "Ok", Arity: < 2 } })
            {
                continue;
            }

            ITypeSymbol? error = null;
            ITypeSymbol? authoredError = null;
            if (outcome is
                {
                    Kind: BoundLeafOutcomes.OutcomeKind.Valid or BoundLeafOutcomes.OutcomeKind.NonConcreteError,
                    Method.Name: "Error"
                })
            {
                error = outcome.Method.TypeArguments[0];
                authoredError = ((IMethodSymbol)site.Binding.Symbol!).TypeArguments[0];
            }
            else if (site.Binding.Symbol is null
                && site.Expression is InvocationExpressionSyntax call
                && LeafOutcomes.IsFlowCall(site.Binding, symbols))
            {
                var name = SymbolExtensions.NameOf(call.Expression);
                if (name == "Ok")
                {
                    continue;
                }

                if (name == "Error")
                {
                    authoredError = SymbolExtensions.FindFailureType(site.Model, call, CancellationToken);
                    error = authoredError is null ? null : site.Substitute(authoredError);
                    if (error is null or { TypeKind: TypeKind.Error })
                    {
                        hasOpenErrors = true;
                        continue;
                    }
                }
            }

            if (error is not null
                && FindContractErrorName(error, compilation, method.ContainingType) is not null)
            {
                errors.Add(ErrorTypeInfo.From(error, compilation));
            }
            else
            {
                if (authoredError is not null
                    && SymbolExtensions.HasOpenType(authoredError, TypeParameterKind.Method)
                    && (
                        context.TypeArguments is not null
                        || !context.IsPrivateTemplate && site.TypeArguments is not null))
                {
                    context.Diagnostics.Add(
                        ErrorTypeDiagnostic
                            .At(
                                site.Expression.GetLocation(),
                                Owner.TypeName(),
                                site.Expression.ToString(),
                                error?.ToDisplayString(),
                                null)
                            .Build());
                }
                hasRejectedOutcome = true;
            }
        }

        contract = (
            new(errors.OrderBy(static error => error.Name, StringComparer.Ordinal)),
            hasRejectedOutcome,
            hasOpenErrors,
            null);
        contracts.Add(method, contract);
        return contract;
    }
}
