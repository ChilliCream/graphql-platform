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
        CancellationToken cancellationToken)
    {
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
        var selected = info.Symbol as IMethodSymbol;
        if (selected is null
            && info.CandidateReason == CandidateReason.OverloadResolutionFailure)
        {
            // A generated step interface can make the conversion valid later, but
            // the struct's parameterless constructor cannot accept any arguments.
            var hasArguments = creation.ArgumentList is { Arguments.Count: > 0 };
            foreach (var candidate in info.CandidateSymbols)
            {
                if (candidate is IMethodSymbol { Parameters.IsEmpty: true } && hasArguments)
                {
                    continue;
                }
                if (selected is not null || candidate is not IMethodSymbol constructor)
                {
                    return null;
                }
                selected = constructor;
            }
        }
        return IsSameConstructor(positional, selected) ? new(type, imported) : null;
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
