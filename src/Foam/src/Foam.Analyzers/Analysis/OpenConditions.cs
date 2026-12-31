using System.Collections.Immutable;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Reads conditions that name a type parameter of the step, and replaces them with the type arguments of a call.
/// </summary>
internal static class OpenConditions
{
    /// <summary>
    /// Reads the named type parameters. The type argument of a constructed owner is a fact at once.
    /// <paramref name="skipErrorTypes"/> leaves out a condition whose type argument is an error type.
    /// </summary>
    public static (EquatableArray<string> Facts, EquatableArray<string> Open) Read(
        ISymbol owner,
        ImmutableArray<AttributeData> attributes,
        ImmutableArray<INamedTypeSymbol> definitions,
        Compilation compilation,
        bool skipErrorTypes = false,
        Func<ITypeSymbol, string?>? writeFact = null)
    {
        List<string>? names = null;
        foreach (var attribute in attributes)
        {
            if (attribute.AttributeClass.IsDefinition(definitions)
                && !AnswerProofInspector.DependsOnAnswer(attribute)
                && ReadName(attribute) is { } name)
            {
                (names ??= []).Add(name);
            }
        }
        return names is null ? default : Read(owner, names, compilation, skipErrorTypes, writeFact);
    }

    public static (EquatableArray<string> Facts, EquatableArray<string> Open) Read(
        ISymbol owner,
        IEnumerable<string> names,
        Compilation compilation,
        bool skipErrorTypes,
        Func<ITypeSymbol, string?>? writeFact = null)
        => owner is IMethodSymbol { IsGenericMethod: true } factory
            ? Read(names, factory.TypeParameters, factory.TypeArguments, compilation, skipErrorTypes, writeFact)
            : Read(
                names,
                owner.ContainingType.TypeParameters,
                owner.ContainingType.TypeArguments,
                compilation,
                skipErrorTypes,
                writeFact);

    public static (EquatableArray<string> Facts, EquatableArray<string> Open) Read(
        IEnumerable<string> names,
        ImmutableArray<ITypeParameterSymbol> parameters,
        ImmutableArray<ITypeSymbol> arguments,
        Compilation compilation,
        bool skipErrorTypes,
        Func<ITypeSymbol, string?>? writeFact = null)
    {
        List<string>? facts = null;
        List<string>? open = null;
        foreach (var name in names)
        {
            var index = 0;
            while (index < parameters.Length && parameters[index].Name != name)
            {
                index++;
            }
            if (index < parameters.Length
                && (writeFact is null ? FindFact(arguments[index], compilation) : writeFact(arguments[index]))
                    is { } fact)
            {
                (facts ??= []).Add(fact);
            }
            else if (!skipErrorTypes || index == parameters.Length || !IsErrorType(arguments[index]))
            {
                (open ??= []).Add(name);
            }
        }
        return (facts is null ? default : new(facts), open is null ? default : new(open));
    }

    /// <summary>
    /// Reads the parameter name of a condition, or null if C# rejects the argument.
    /// </summary>
    public static string? ReadName(AttributeData attribute)
        => attribute.ConstructorArguments.Length == 1
        && attribute.ConstructorArguments[0] is { Kind: TypedConstantKind.Primitive } argument
            ? argument.Value as string ?? ""
            : null;

    /// <summary>
    /// Names the type argument as a fact, or returns null if a type parameter is left in it or generated code cannot
    /// name it. The runtime name ignores what an attribute cannot hold, such as nullable annotations.
    /// </summary>
    public static string? FindFact(ITypeSymbol type, Compilation compilation, INamedTypeSymbol? owner = null)
        => IsClosed(type) && ImportedStepContracts.For(compilation).CanNameCondition(type, owner)
            ? GeneratedTypeNames.For(compilation).Format(type, runtime: true)
            : null;

    public static ITypeSymbol? FindArgument(ISymbol symbol, string name)
    {
        var (parameters, arguments) = symbol switch
        {
            IMethodSymbol { IsGenericMethod: true } method => (method.TypeParameters, method.TypeArguments),
            INamedTypeSymbol type => (type.TypeParameters, type.TypeArguments),
            _ => (symbol.ContainingType.TypeParameters, symbol.ContainingType.TypeArguments)
        };
        for (var index = 0; index < parameters.Length; index++)
        {
            if (parameters[index].Name == name)
            {
                return arguments[index];
            }
        }
        return null;
    }

    /// <summary>
    /// Whether C# reports the type argument, unless another generator adds the type. A call can lose a proof for it
    /// without FOAM407, because a step that needs the proof still fails. A lost precondition always needs FOAM407.
    /// </summary>
    public static bool IsErrorType(ITypeSymbol type)
        => !ValueExpressionInspector.IsUninferred(type)
        && SymbolExtensions.HasTypePart(type, static part => part.TypeKind == TypeKind.Error);

    /// <summary>
    /// Finds the target of the call and fills in the type arguments. A condition whose type argument is unknown is
    /// left out, because its name says nothing about the fact. <paramref name="childType"/> is the certain type of the
    /// child's value once the child is analyzed. It decides a type argument that the call alone does not tell.
    /// </summary>
    public static StepContract? Close(
        CallOperationInfo call,
        StepBinding binding,
        FlowState state,
        out IReadOnlyList<string> unknown,
        FlowTypeInfo? childType = null)
    {
        unknown = [];
        if (binding.Contract is not { HasOpenConditions: true } contract)
        {
            return binding.Contract;
        }

        // The contract of a referenced step already has the type arguments that are known.
        var types = binding.Imported ? null : ConditionAnalysis.FindConstructedTypes(call, contract);
        var arguments = types?.Target == contract.Identity ? types.TypeArguments : default;
        var missing = new List<string>();
        HashSet<(string Fact, string Scope)>? privateConditions = null;
        var closed = contract with
        {
            Inputs = new(
                contract.Inputs.Select(input =>
                    input with
                    {
                        Requires = Fill(input.Requires, input.OpenRequires),
                        OpenRequires = default,
                        Ensures = Fill(input.Ensures, input.OpenEnsures, skipErrorTypes: true),
                        OpenEnsures = default,
                        AnswerProofs = FillAnswers(input.AnswerProofs)
                    }
                )),
            Ensures = Fill(contract.Ensures, contract.OpenEnsures, skipErrorTypes: true),
            OpenEnsures = default
        };
        unknown = missing;
        return privateConditions is null ? closed : closed with { PrivateConditions = new(privateConditions) };

        EquatableArray<string> Fill(
            EquatableArray<string> facts,
            EquatableArray<string> open,
            bool skipErrorTypes = false)
        {
            if (open.Count == 0)
            {
                return facts;
            }
            var filled = facts.ToList();
            foreach (var name in open)
            {
                if (Find(name, skipErrorTypes) is { } fact)
                {
                    filled.Add(fact);
                }
            }
            return new(filled);
        }

        EquatableArray<AnswerProofInfo> FillAnswers(EquatableArray<AnswerProofInfo> proofs)
            => proofs.All(static proof => !proof.IsOpen)
                ? proofs
                : new(
                    proofs
                        .Select(proof =>
                            !proof.IsOpen ? proof
                            : Find(proof.Fact, skipErrorTypes: true) is { } fact ? new(fact, proof.When)
                            : null)
                        .OfType<AnswerProofInfo>());

        string? Find(string name, bool skipErrorTypes)
        {
            var argument = arguments.FirstOrDefault(argument => argument.Name == name);
            var inferred = argument.Fact is null
                ? contract.HasChildType(name)
                    ? childType
                    : FindArgumentType(name)
                : null;
            var fact = argument.Fact ?? inferred?.Fact;
            if (fact is not null)
            {
                foreach (var scope in inferred?.PrivateFactScopes ?? argument.PrivateScopes)
                {
                    (privateConditions ??= [.. contract.PrivateConditions]).Add((fact, scope));
                }
            }
            if (fact is null && !(skipErrorTypes && argument.IsErrorType) && !missing.Contains(name))
            {
                missing.Add(name);
            }
            return fact;
        }

        FlowTypeInfo? FindArgumentType(string name)
        {
            var parameter = contract
                .Inputs.Select(static input => input.StaticType)
                .FirstOrDefault(type => type is { IsTypeParameter: true } && type.WithoutNull().DisplayName == name);
            return ConditionAnalysis.FindArgumentType(call, contract, parameter, state);
        }
    }

    private static bool IsClosed(ITypeSymbol type)
        => type switch
        {
            IArrayTypeSymbol array => IsClosed(array.ElementType),
            INamedTypeSymbol named => named.TypeArguments.All(IsClosed)
                && (named.ContainingType is null || IsClosed(named.ContainingType)),
            _ => type.TypeKind == TypeKind.Dynamic
        };
}
