using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analyzers;

internal readonly record struct StepRequirement(ITypeSymbol Condition, string? Input)
{
    public static List<StepRequirement>? Read(
        INamedTypeSymbol step,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        List<StepRequirement>? requirements = null;
        Read(step, input: null);
        foreach (var constructor in step.InstanceConstructors)
        {
            if (constructor.Parameters.Any(parameter =>
                    parameter.HasAttribute(symbols.RequiresAttribute)
                    || parameter.HasAttribute(symbols.RequiresNameAttribute)
                ) && IsPositional(constructor, step, symbols, cancellationToken))
            {
                foreach (var input in constructor.Parameters)
                {
                    Read(input, input.Name);
                }
                break;
            }
        }
        return requirements;

        void Read(ISymbol owner, string? input)
        {
            foreach (var attribute in owner.GetAttributes())
            {
                ITypeSymbol? condition = null;
                if (attribute.AttributeClass is { } type
                    && type.IsDefinition(symbols.RequiresAttribute))
                {
                    condition = type.TypeArguments[0];
                }
                else if (attribute.AttributeClass.IsDefinition(symbols.RequiresNameAttribute)
                    && attribute.ConstructorArguments.FirstOrDefault().Value is string name)
                {
                    for (var i = 0; i < step.Arity; i++)
                    {
                        if (step.TypeParameters[i].Name == name)
                        {
                            condition = step.TypeArguments[i];
                            break;
                        }
                    }
                }
                // A metadata contract still requires a condition whose assembly is not referenced.
                if (condition is not null
                    && (condition.TypeKind != TypeKind.Error || step.DeclaringSyntaxReferences.IsEmpty))
                {
                    (requirements ??= []).Add(new(condition, input));
                }
            }
        }
    }

    private static bool IsPositional(
        IMethodSymbol constructor,
        INamedTypeSymbol step,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        if (constructor.Parameters[0].DeclaringSyntaxReferences.FirstOrDefault() is { } declaration)
        {
            return declaration.GetSyntax(cancellationToken)
                is ParameterSyntax { Parent.Parent: RecordDeclarationSyntax };
        }

        // Metadata does not distinguish a positional constructor from an authored one. Match the emitted factory.
        foreach (var container in step.ContainingNamespace.GetTypeMembers("Steps", 0))
        {
            foreach (var member in container.GetMembers(step.Name))
            {
                if (member is not IMethodSymbol method
                    || !CompositionOperations.IsFactory(method, symbols)
                    || method.ReturnType is not INamedTypeSymbol returned
                    || !SymbolEqualityComparer.Default.Equals(returned.OriginalDefinition, step.OriginalDefinition)
                    || method.Parameters.Length != constructor.Parameters.Length)
                {
                    continue;
                }
                foreach (var candidate in returned.InstanceConstructors)
                {
                    if (SymbolEqualityComparer.Default.Equals(
                            candidate.OriginalDefinition,
                            constructor.OriginalDefinition)
                        && candidate
                            .Parameters.Zip(
                                method.Parameters,
                                static (input, factory) =>
                                    CSharpIdentifier.GetParameterName(input.Name)
                                        == CSharpIdentifier.Escape(factory.Name)
                                    && SymbolEqualityComparer.Default.Equals(input.Type, factory.Type))
                            .All(static match => match))
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }
}
