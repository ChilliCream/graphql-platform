using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Recognizes Mocha dispatch and step message contracts.
/// </summary>
internal sealed class MochaMessageInspector(InspectionContext context, ITypeSymbol value) : ISyntaxInspector
{
    public static bool IsDispatch(IMethodSymbol method, ITypeSymbol? receiver, KnownTypeSymbols symbols)
    {
        if (method.IsStatic || method.Name is not ("SendAsync" or "QueryAsync" or "HandleAsync"))
        {
            return false;
        }

        return method.Name == "HandleAsync"
            ? Implements(symbols.QueryHandler)
                || Implements(symbols.CommandHandler)
                || Implements(symbols.CommandResponseHandler)
            : Implements(symbols.Sender);

        bool Implements(ImmutableArray<INamedTypeSymbol> contracts)
        {
            foreach (var contract in contracts)
            {
                if (method.ImplementsInterfaceMethod(receiver, contract))
                {
                    return true;
                }
            }
            return false;
        }
    }

    public bool TryHandle(
        KnownTypeSymbols symbols,
        SyntaxNode node,
        SemanticModel model,
        CancellationToken cancellationToken,
        out SyntaxInfo? info)
    {
        info = null;
        if (node is not RecordDeclarationSyntax record)
        {
            return false;
        }
        var compilation = model.Compilation;
        var type = context.Type;
        var site = context.Site;
        var diagnostics = context.Diagnostics;
        if (record.BaseList is null && type.DeclaringSyntaxReferences.Length == 1)
        {
            return false;
        }

        if (symbols.MediatorHost is null)
        {
            return false;
        }

        MediatorMessageInfo? message = null;
        INamedTypeSymbol? firstInterface = null;
        var comparer = SymbolEqualityComparer.Default;
        foreach (var implemented in type.AllInterfaces)
        {
            var definition = implemented.OriginalDefinition;
            var query = comparer.Equals(definition, symbols.Query);
            if (!query
                && !comparer.Equals(definition, symbols.Command)
                && !comparer.Equals(definition, symbols.CommandResponse))
            {
                continue;
            }
            if (message is not null)
            {
                diagnostics.Add(
                    FoamDiagnosticBuilder
                        .Create(Errors.MultipleMessageInterfaces, site)
                        .Step(type.TypeName())
                        .What(string.Format(MochaMessageInspector_TryHandle_What, type.Name))
                        .Found(string.Format(MochaMessageInspector_TryHandle_Found, firstInterface, implemented))
                        .Guide(MochaMessageInspector_TryHandle_Guide)
                        .Build());
                return false;
            }

            // A reference to the generated nested union is still unresolved at this point.
            var response = implemented.TypeArguments.FirstOrDefault();
            var kind = response switch
            {
                null => ResponseKind.None,
                IErrorTypeSymbol { Name: "Result", Arity: 0, CandidateSymbols.IsEmpty: true } nested
                    when MochaResponseInspector.IsGeneratedResult(
                        compilation,
                        type,
                        implemented,
                        nested,
                        cancellationToken) => ResponseKind.Result,
                _ => ResponseKind.Value
            };
            var declaredResponse = response?.ToDisplayString() ?? "none";
            if (type.Arity > 0)
            {
                // A generic step cannot be a message at all, so no advice about its response or interfaces applies.
                info = new MediatorMessageInfo(query, kind, declaredResponse);
                return true;
            }

            if (kind == ResponseKind.None && !value.IsDefinition(symbols.Unit)
                || kind == ResponseKind.Value && !SymbolEqualityComparer.IncludeNullability.Equals(response, value))
            {
                var execution = type.GetMembers("Execute").OfType<IMethodSymbol>().First();
                var errors = execution.ReturnType.IsDefinition(symbols.Step) ? "unknown" : "none";
                if (LeafOutcomes.ReturnsOutcome(execution.ReturnType, symbols)
                    && execution.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken)
                        is MethodDeclarationSyntax body)
                {
                    var bodyModel = compilation.GetSemanticModel(body.SyntaxTree);
                    LeafInspector.Instance.TryHandle(symbols, body, bodyModel, cancellationToken, out var leaf);
                    var inferred = ((LeafSyntaxInfo)leaf!).Errors;
                    errors = inferred.Count == 0 ? "none" : string.Join(", ", inferred);
                }
                diagnostics.Add(
                    MessageContractValidator.IncompatibleResponse(
                        site,
                        type.Name,
                        type.TypeName(),
                        (declaredResponse, value.ToDisplayString(), errors),
                        $"{(query ? "IQuery" : "ICommand")}<{CSharpIdentifier.Escape(type.Name)}.Result>"));
                return false;
            }
            message = new MediatorMessageInfo(query, kind, declaredResponse);
            firstInterface = implemented;
        }
        if (message is not null && type.GetFactoryAccessibility() == Accessibility.Private)
        {
            diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.TypeCannotBeNamed, site)
                    .Step(type.TypeName())
                    .What(string.Format(MochaMessageInspector_InaccessibleMessage_What, type.Name))
                    .Guide(MochaMessageInspector_InaccessibleMessage_Guide)
                    .Build());
            message = message with { IsVisibleToAssembly = false };
        }

        info = message;
        return message is not null;
    }
}
