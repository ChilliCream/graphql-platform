using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analyzers;

internal readonly record struct StepRequirement(ITypeSymbol Condition, string? Input)
{
    public static bool HasContract(INamedTypeSymbol step, Compilation compilation, KnownTypeSymbols symbols)
        => step.HasAttribute(symbols.StepAttribute)
        || step.HasAttribute(symbols.StepContractAttribute)
            && !SymbolEqualityComparer.Default.Equals(step.ContainingAssembly, compilation.Assembly)
            && step.AllInterfaces.Any(item => item.IsDefinition(symbols.Step));

    public static List<StepRequirement>? Read(
        INamedTypeSymbol step,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        List<StepRequirement>? requirements = null;
        foreach (var (_, attribute) in StepScopeRequirements.Read(step, symbols))
        {
            Add(attribute.AttributeClass!.TypeArguments[0], input: null);
        }

        if (!step.HasAttribute(symbols.StepAttribute) && step.HasAttribute(symbols.StepContractAttribute))
        {
            // A stored value does not identify the constructor that supplied its inputs.
            foreach (var constructor in step.InstanceConstructors)
            {
                foreach (var input in constructor.Parameters)
                {
                    Read(input, input.Name);
                }
            }
            return requirements;
        }

        var canonical = step.HasAttribute(symbols.StepAttribute)
            ? ImportedStepContracts.FindConstructorFactory(step, symbols)
            : null;
        var positional =
            canonical?.Constructor
            ?? step.InstanceConstructors.FirstOrDefault(constructor =>
                !constructor.Parameters.IsEmpty && IsPositional(constructor, step, symbols, cancellationToken)
            );
        if (positional is not null)
        {
            foreach (var input in positional.Parameters)
            {
                Read(input, input.Name);
                if (canonical is { Factory: var factory })
                {
                    Read(factory.Parameters[input.Ordinal], input.Name);
                }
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
                    var method = owner.ContainingSymbol as IMethodSymbol;
                    var typeParameters = method is { MethodKind: MethodKind.Ordinary }
                        ? method.TypeParameters
                        : step.TypeParameters;
                    var typeArguments = method is { MethodKind: MethodKind.Ordinary }
                        ? method.TypeArguments
                        : step.TypeArguments;
                    for (var i = 0; i < typeParameters.Length; i++)
                    {
                        if (typeParameters[i].Name == name)
                        {
                            condition = typeArguments[i];
                            break;
                        }
                    }
                }
                if (condition is not null)
                {
                    Add(condition, input);
                }
            }
        }

        void Add(ITypeSymbol condition, string? input)
        {
            // A metadata contract still requires a condition whose assembly is not referenced.
            if ((condition.TypeKind != TypeKind.Error || step.DeclaringSyntaxReferences.IsEmpty)
                && requirements?.Any(requirement =>
                    requirement.Input == input
                    && SymbolEqualityComparer.Default.Equals(requirement.Condition, condition)
                ) != true)
            {
                (requirements ??= []).Add(new(condition, input));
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

        return ImportedStepContracts.FindMetadataPositionalConstructor(step, symbols) is { } positional
            && SymbolEqualityComparer.Default.Equals(positional, constructor);
    }
}
