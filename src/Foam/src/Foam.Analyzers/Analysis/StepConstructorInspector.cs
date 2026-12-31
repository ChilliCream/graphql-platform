using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Resolves the positional constructor that can carry a step's contract.
/// </summary>
internal static class StepConstructorInspector
{
    public static Binding? Inspect(
        ObjectCreationExpressionSyntax creation,
        INamedTypeSymbol owner,
        SemanticModel model,
        KnownTypeSymbols symbols,
        OverloadBinder overloads,
        CancellationToken cancellationToken,
        out IMethodSymbol? selected)
    {
        selected = null;
        if (creation.Initializer is not null
            || model.GetTypeInfo(creation.Type, cancellationToken).Type is not INamedTypeSymbol type
            || !type.HasAttribute(symbols.StepAttribute))
        {
            return null;
        }

        StepContract? imported = null;
        IMethodSymbol positional;
        if (SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, model.Compilation.Assembly))
        {
            if (FindSourceConstructor(type, cancellationToken) is not { } source)
            {
                return null;
            }
            positional = source;
        }
        else
        {
            if (ImportedStepContracts.For(model.Compilation).ReadPositionalConstructor(type, owner) is not { } match)
            {
                return null;
            }
            (positional, imported) = match;
        }

        var info = model.GetSymbolInfo(creation, cancellationToken);
        selected = info.Symbol as IMethodSymbol;
        if (selected is not null
            || info.CandidateReason != CandidateReason.OverloadResolutionFailure)
        {
            return IsSameConstructor(positional, selected) ? new(type, imported) : null;
        }

        // A generated step interface can make the conversion valid later, but
        // the struct's parameterless constructor cannot accept any arguments.
        var hasArguments = creation.ArgumentList is { Arguments.Count: > 0 };
        IMethodSymbol? possible = null;
        foreach (var candidate in info.CandidateSymbols)
        {
            if (candidate is not IMethodSymbol constructor)
            {
                return null;
            }
            if (constructor.Parameters.IsEmpty && hasArguments)
            {
                continue;
            }
            if (possible is not null)
            {
                // A generated factory can give the argument a type that disambiguates the primary and copy constructors.
                if (imported is not null
                    || !info.CandidateSymbols.Any(item => IsSameConstructor(positional, item as IMethodSymbol))
                    || FindPrimaryDeclaration(positional, cancellationToken) is not { } declaration)
                {
                    return null;
                }

                selected = overloads.BindOther(creation, cancellationToken) as IMethodSymbol;
                return
                    selected is not null
                    && FindPrimaryDeclaration(selected, cancellationToken) is { } rebound
                    && declaration.SyntaxTree == rebound.SyntaxTree
                    && declaration.Span == rebound.Span
                    ? new(type, imported)
                    : null;
            }
            possible = constructor;
        }
        return IsSameConstructor(positional, possible) ? new(type, imported) : null;
    }

    public static RecordDeclarationSyntax? FindPrimaryDeclaration(
        IMethodSymbol constructor,
        CancellationToken cancellationToken)
        => constructor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken)
        as RecordDeclarationSyntax;

    public static IMethodSymbol? FindSourceConstructor(INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        IMethodSymbol? parameterless = null;
        foreach (var constructor in type.InstanceConstructors)
        {
            if (FindPrimaryDeclaration(constructor, cancellationToken) is { ParameterList: not null })
            {
                return constructor;
            }
            if (constructor is { IsImplicitlyDeclared: true, Parameters.IsEmpty: true })
            {
                parameterless = constructor;
            }
        }
        return parameterless;
    }

    public static bool IsSameConstructor(IMethodSymbol expected, IMethodSymbol? actual)
        => SymbolEqualityComparer.Default.Equals(expected.OriginalDefinition, actual?.OriginalDefinition);

    internal readonly record struct Binding(INamedTypeSymbol Type, StepContract? Imported);
}
