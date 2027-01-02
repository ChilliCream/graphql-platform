using Foam.Analyzers.Analysis;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analyzers;

internal readonly record struct StepRequirement(ITypeSymbol Condition, string? Input, bool OnResult)
{
    public bool IsScope => Input is null && !OnResult;

    public bool IsLocalHandwrittenResult { get; private init; }

    public static bool HasContract(INamedTypeSymbol step, Compilation compilation, KnownTypeSymbols symbols)
        => FindContract(step, compilation, symbols) is not null;

    private static INamedTypeSymbol? FindContract(
        INamedTypeSymbol? step,
        Compilation compilation,
        KnownTypeSymbols symbols)
    {
        for (
            var type = step;
            type is { SpecialType: SpecialType.None, TypeKind: not TypeKind.Error };
            type = type.BaseType)
        {
            if (type.HasAttribute(symbols.StepAttribute)
                || type.HasAttribute(symbols.StepContractAttribute)
                    && type.AllInterfaces.Any(item => item.IsDefinition(symbols.Step))
                    && (
                        !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly)
                        || HasResultMetadata(type, symbols)))
            {
                return type;
            }
        }

        return null;
    }

    public static bool HasResultMetadata(INamedTypeSymbol step, KnownTypeSymbols symbols)
        => ReadResultMetadata(step, symbols).Any();

    public static List<StepRequirement>? Read(
        INamedTypeSymbol? step,
        Compilation compilation,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        List<StepRequirement>? requirements = null;
        for (
            var type = FindContract(step, compilation, symbols);
            type is not null;
            type = FindContract(type.BaseType, compilation, symbols))
        {
            requirements = ReadDeclared(type, compilation, symbols, cancellationToken, requirements);
        }

        return requirements;
    }

    private static List<StepRequirement>? ReadDeclared(
        INamedTypeSymbol step,
        Compilation compilation,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken,
        List<StepRequirement>? requirements)
    {
        var imported = !SymbolEqualityComparer.Default.Equals(step.ContainingAssembly, compilation.Assembly);
        var handwritten = !step.HasAttribute(symbols.StepAttribute);
        foreach (var (_, attribute) in StepScopeRequirements.Read(step, symbols))
        {
            Add(attribute.AttributeClass!.TypeArguments[0], input: null);
        }

        if (handwritten)
        {
            // A stored value does not identify the constructor or factory that supplied its inputs.
            foreach (var constructor in step.InstanceConstructors)
            {
                foreach (var input in constructor.Parameters)
                {
                    Read(input, input.Name);
                }
            }
            var imports = ImportedStepContracts.For(compilation);
            foreach (var factory in imports.FindGuardedFactories(step, cancellationToken))
            {
                foreach (var input in factory.Parameters)
                {
                    Read(input, input.Name, factory);
                }
            }
        }
        else
        {
            var canonical = ImportedStepContracts.FindConstructorFactory(step, symbols);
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
        }

        if (imported || handwritten)
        {
            foreach (var condition in ReadResultMetadata(step, symbols))
            {
                Add(condition ?? compilation.CreateErrorTypeSymbol(null, "?", 0), input: null, onResult: true);
            }
        }
        else if (step.GetMembers("Execute") is { Length: 1 } methods
            && methods[0] is IMethodSymbol execute)
        {
            foreach (var attribute in execute.GetReturnTypeAttributes())
            {
                if (attribute.AttributeClass is { } type
                    && type.IsDefinition(symbols.RequiresAttribute))
                {
                    Add(type.TypeArguments[0], input: null, onResult: true);
                }
            }
        }
        return requirements;

        void Read(IParameterSymbol parameter, string input, IMethodSymbol? storedFactory = null)
        {
            foreach (var attribute in parameter.GetAttributes())
            {
                ITypeSymbol? condition = null;
                if (attribute.AttributeClass is { } type
                    && type.IsDefinition(symbols.RequiresAttribute))
                {
                    condition = type.TypeArguments[0];
                }
                else if (attribute.AttributeClass.IsDefinition(symbols.RequiresNameAttribute))
                {
                    var name = OpenConditions.ReadName(attribute);
                    if (handwritten)
                    {
                        condition =
                            name is not { Length: > 0 } ? null
                            : storedFactory is null ? FindConstructorArgument(step, name)
                            : FindStoredFactoryArgument(step, storedFactory, name);
                        condition ??= compilation.CreateErrorTypeSymbol(null, name is { Length: > 0 } ? name : "?", 0);
                    }
                    else if (name is not null)
                    {
                        condition = parameter.ContainingSymbol switch
                        {
                            IMethodSymbol { MethodKind: MethodKind.Ordinary, IsGenericMethod: true } method =>
                                OpenConditions.FindArgument(method, name),
                            IMethodSymbol { MethodKind: MethodKind.Ordinary } => null,
                            _ => OpenConditions.FindArgument(step, name)
                        };
                    }
                }
                if (condition is not null)
                {
                    Add(condition, input, fromFactory: storedFactory is not null);
                }
            }
        }

        void Add(ITypeSymbol condition, string? input, bool onResult = false, bool fromFactory = false)
        {
            // A contract still requires a condition whose assembly is not referenced.
            if ((condition.TypeKind != TypeKind.Error || imported || handwritten)
                && requirements?.Any(requirement =>
                    SymbolEqualityComparer.Default.Equals(requirement.Condition, condition)
                    && requirement.OnResult == onResult
                    && (
                        requirement.Input == input
                        || fromFactory
                            && input is not null
                            && requirement.Input is { } prior
                            && CSharpIdentifier.GetParameterName(prior) == CSharpIdentifier.Escape(input))
                ) != true)
            {
                (requirements ??= []).Add(
                    new(condition, input, onResult)
                    {
                        IsLocalHandwrittenResult = onResult && handwritten && !imported
                    });
            }
        }
    }

    private static IEnumerable<ITypeSymbol?> ReadResultMetadata(INamedTypeSymbol step, KnownTypeSymbols symbols)
    {
        var attribute = step.GetAttributes()
            .FirstOrDefault(data => data.AttributeClass.IsDefinition(symbols.StepContractAttribute));
        if (attribute?.NamedArguments.FirstOrDefault(static item => item.Key == "RequiresResult")
            is not { Key: "RequiresResult", Value: var argument })
        {
            return [];
        }

        return argument switch
        {
            { Kind: TypedConstantKind.Array, IsNull: false } => argument.Values.Select(static item =>
                item.Value as ITypeSymbol
            ),
            { Kind: TypedConstantKind.Error } => [null],
            _ => []
        };
    }

    private static ITypeSymbol? FindConstructorArgument(INamedTypeSymbol step, string name)
    {
        for (var type = step; type is not null; type = type.ContainingType)
        {
            if (OpenConditions.FindArgument(type, name) is { } condition)
            {
                return condition;
            }
        }
        return null;
    }

    private static ITypeSymbol? FindStoredFactoryArgument(INamedTypeSymbol step, IMethodSymbol factory, string name)
    {
        if (OpenConditions.FindArgument(factory, name) is not { } parameter)
        {
            return null;
        }

        var returned = (INamedTypeSymbol)factory.ReturnType;
        while (returned is not null)
        {
            for (var index = 0; index < returned.TypeArguments.Length; index++)
            {
                if (SymbolEqualityComparer.Default.Equals(returned.TypeArguments[index], parameter))
                {
                    return step.TypeArguments[index];
                }
            }
            returned = returned.ContainingType;
            step = step.ContainingType;
        }
        return null;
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
