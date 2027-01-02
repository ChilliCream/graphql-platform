using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Identifies an unresolved response that refers to the message's own generated union.
/// </summary>
internal static class MochaResponseInspector
{
    public static bool IsGeneratedResult(
        Compilation compilation,
        INamedTypeSymbol message,
        INamedTypeSymbol implemented,
        IErrorTypeSymbol response,
        CancellationToken cancellationToken)
    {
        var comparer = SymbolEqualityComparer.Default;
        if (response.ContainingType is { } owner)
        {
            return comparer.Equals(owner, message);
        }

        // Binding the message's base list can lose the qualifier on a reference to the message itself.
        var hasProof = false;
        foreach (var declaration in message.DeclaringSyntaxReferences)
        {
            if (declaration.GetSyntax(cancellationToken) is not RecordDeclarationSyntax { BaseList: { } bases })
            {
                continue;
            }

            var model = compilation.GetSemanticModel(declaration.SyntaxTree);
            foreach (var entry in bases.Types)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (model.GetTypeInfo(entry.Type, cancellationToken).Type is not INamedTypeSymbol bound
                    || !comparer.Equals(bound, implemented) && !bound.AllInterfaces.Contains(implemented, comparer))
                {
                    continue;
                }

                if (!HasOwnResult(model, entry.Type, implemented.OriginalDefinition, message, cancellationToken))
                {
                    return false;
                }
                hasProof = true;
            }
        }
        return hasProof;
    }

    private static bool HasOwnResult(
        SemanticModel model,
        TypeSyntax syntax,
        INamedTypeSymbol definition,
        INamedTypeSymbol message,
        CancellationToken cancellationToken)
    {
        (model, syntax) = ResolveAlias(model, syntax, cancellationToken);
        if (model.GetSpeculativeTypeInfo(syntax.SpanStart, syntax, SpeculativeBindingOption.BindAsTypeOrNamespace).Type
            is not INamedTypeSymbol rebound)
        {
            return false;
        }

        var comparer = SymbolEqualityComparer.Default;
        var contract = FindInterface(rebound);
        if (IsOwnResult(contract?.TypeArguments[0]))
        {
            return true;
        }

        // Resolve a response alias at the argument that supplies the Mocha interface's type parameter.
        var openContract = FindInterface(rebound.OriginalDefinition);
        var name = syntax switch
        {
            QualifiedNameSyntax qualified => qualified.Right,
            AliasQualifiedNameSyntax qualified => qualified.Name,
            SimpleNameSyntax simple => simple,
            _ => null
        };
        if (openContract?.TypeArguments[0] is not ITypeParameterSymbol parameter
            || !comparer.Equals(parameter.ContainingSymbol, rebound.OriginalDefinition)
            || name is not GenericNameSyntax generic
            || parameter.Ordinal >= generic.TypeArgumentList.Arguments.Count)
        {
            return false;
        }

        var argument = generic.TypeArgumentList.Arguments[parameter.Ordinal];
        var (argumentModel, target) = ResolveAlias(model, argument, cancellationToken);
        return target != argument && IsOwnResult(argumentModel.GetTypeInfo(target, cancellationToken).Type);

        INamedTypeSymbol? FindInterface(INamedTypeSymbol type)
            => comparer.Equals(type.OriginalDefinition, definition)
                ? type
                : type.AllInterfaces.FirstOrDefault(i => comparer.Equals(i.OriginalDefinition, definition));

        bool IsOwnResult(ITypeSymbol? type)
            => type is IErrorTypeSymbol { Name: "Result", Arity: 0, CandidateSymbols.IsEmpty: true } unresolved
            && comparer.Equals(unresolved.ContainingType, message);
    }

    private static (SemanticModel Model, TypeSyntax Syntax) ResolveAlias(
        SemanticModel model,
        TypeSyntax syntax,
        CancellationToken cancellationToken)
    {
        if (syntax is not IdentifierNameSyntax name)
        {
            return (model, syntax);
        }

        var alias = model.GetAliasInfo(name, cancellationToken);
        if (alias is null)
        {
            var declarations = model.LookupNamespacesAndTypes(name.SpanStart, name: name.Identifier.ValueText);
            alias = declarations.Length == 1 ? declarations[0] as IAliasSymbol : null;
        }

        if (alias?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) is UsingDirectiveSyntax
            {
                NamespaceOrType: { } target
            })
        {
            return (model.Compilation.GetSemanticModel(target.SyntaxTree), target);
        }
        return (model, syntax);
    }
}
