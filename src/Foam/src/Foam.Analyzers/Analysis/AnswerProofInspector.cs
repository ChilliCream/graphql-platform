using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Reads the proofs that depend on an answer, which a leaf or a method gives.
/// </summary>
internal static class AnswerProofInspector
{
    /// <summary>
    /// Whether the author wrote <c>When</c>. Success alone then proves nothing, whatever the value is.
    /// </summary>
    public static bool DependsOnAnswer(AttributeData attribute) => FindWhen(attribute) is not null;

    public static EquatableArray<AnswerProofInfo> Read(
        IParameterSymbol input,
        KnownTypeSymbols symbols,
        Compilation compilation,
        Func<AttributeData, string?> writeFact,
        Func<ITypeSymbol, string?>? writeTypeArgument = null)
    {
        List<AnswerProofInfo>? proofs = null;
        foreach (var attribute in input.GetAttributes())
        {
            // C# rejects any other value.
            if (FindWhen(attribute) is not { Kind: TypedConstantKind.Primitive, Value: bool when })
            {
                continue;
            }

            if (attribute.AttributeClass.IsDefinition(symbols.ProvesAttribute))
            {
                if (writeFact(attribute) is { } fact)
                {
                    (proofs ??= []).Add(new(fact, when));
                }
            }
            else if (attribute.AttributeClass.IsDefinition(symbols.ProvesNameAttribute)
                && OpenConditions.ReadName(attribute) is { } name)
            {
                var (facts, open) = OpenConditions.Read(
                    input.ContainingSymbol,
                    [name],
                    compilation,
                    skipErrorTypes: true,
                    writeFact: writeTypeArgument);
                if (facts.Count != 0)
                {
                    (proofs ??= []).Add(new(facts[0], when));
                }
                else if (open.Count != 0)
                {
                    (proofs ??= []).Add(new(name, when) { IsOpen = true });
                }
            }
        }
        return proofs is null ? default : new(proofs);
    }

    /// <summary>
    /// Whether the answer of a method can prove a fact. The declaration must return exactly <c>bool</c>, so a type
    /// parameter that stands for <c>bool</c> in one call does not count.
    /// </summary>
    public static bool IsAnswer(IMethodSymbol method)
        => method.MethodKind is MethodKind.Ordinary or MethodKind.ReducedExtension
        && !method.ReturnsByRef
        && !method.ReturnsByRefReadonly
        && method.OriginalDefinition.ReturnType.SpecialType == SpecialType.System_Boolean;

    /// <summary>
    /// Whether the answer of a method proves a fact about one of its inputs.
    /// </summary>
    public static bool HasProof(
        IMethodSymbol method,
        KnownTypeSymbols symbols,
        Compilation compilation,
        INamedTypeSymbol owner,
        MethodTypeArguments? typeArguments = null)
    {
        return IsAnswer(method)
            && (
                method.ContainingType?.ExtensionParameter is { } receiver && HasProof(receiver)
                || (method.ReducedFrom ?? method).Parameters.Any(HasProof));

        bool HasProof(IParameterSymbol input)
            => ReadProofs(input, symbols)
                .Any(attribute =>
                    ReadFact(attribute, ProofOwner(input, method), symbols, compilation, owner, typeArguments)
                        is not null
                );
    }

    /// <summary>
    /// Reads what the answer <c>true</c> of a bound call proves, and the authored value that each fact is about.
    /// </summary>
    public static IEnumerable<(
        SyntaxNode Value,
        string Fact,
        EquatableArray<string> PrivateScopes,
        string AuthoredFact)> ReadCall(
        IInvocationOperation call,
        KnownTypeSymbols symbols,
        Compilation compilation,
        INamedTypeSymbol owner,
        MethodTypeArguments? typeArguments = null,
        bool readOpenWitnesses = false)
    {
        if (!IsAnswer(call.TargetMethod))
        {
            return [];
        }

        // The call passes no value for an omitted input.
        var inputs =
            call
                .Arguments.Where(static argument => argument.ArgumentKind == ArgumentKind.Explicit)
                .Select(static argument => (Input: argument.Parameter, argument.Syntax, argument.Value));
        if (call is { Instance: { } instance, TargetMethod.ContainingType.ExtensionParameter: { } receiver })
        {
            inputs = inputs.Prepend((receiver, instance.Syntax, instance));
        }
        return
            from item in inputs
            where item.Input is not null && KeepsIdentity(item.Value)
            from attribute in ReadProofs(item.Input, symbols)
            let proofOwner = ProofOwner(item.Input, call.TargetMethod)
            let fact = ReadFact(attribute, proofOwner, symbols, compilation, owner, typeArguments, readOpenWitnesses)
            where fact.HasValue
            let condition = fact.GetValueOrDefault()
            select (
                item.Syntax,
                condition.Name,
                new EquatableArray<string>(PrivateConditionScopes.Read(condition.Type)),
                typeArguments is null
                    ? condition.Name
                    : ReadFact(attribute, proofOwner, symbols, compilation, owner, null, readOpenWitnesses: true)?.Name
                        ?? condition.Name);

        // A conversion that creates another object, such as boxing or a declared one, loses the value.
        static bool KeepsIdentity(IOperation value)
        {
            while (value is IConversionOperation conversion)
            {
                if (!ValueExpressionInspector.PreservesIdentity(conversion))
                {
                    return false;
                }
                value = conversion.Operand;
            }
            return true;
        }
    }

    /// <summary>
    /// Whether C# can select another method once the plan knows the types of its values and the steps are generated.
    /// </summary>
    public static bool IsUncertainCall(
        SemanticModel model,
        InvocationExpressionSyntax call,
        CancellationToken cancellationToken,
        MethodTypeArguments? typeArguments = null)
    {
        // C# can also select an overload that takes a step, once an argument has its interface, or one that takes a
        // type of another generator.
        var overloads = UnboundValues.FindOverloads(model, call.Expression, call.ArgumentList, cancellationToken);
        return UnboundValues.IsUncertain(model, call, cancellationToken)
            || overloads
                .SelectMany(static method => method.Parameters)
                .Any(static input => OpenConditions.IsErrorType(input.Type))
            || call.ArgumentList.Arguments.Any(argument =>
                IsOpen(argument.Expression)
                || overloads.Length > 1 && UnboundValues.IsUncertain(model, argument, cancellationToken)
            )
            || call.Expression is MemberAccessExpressionSyntax { Expression: var receiver }
                && model.GetSymbolInfo(receiver, cancellationToken).Symbol is not INamespaceOrTypeSymbol
                && IsOpen(receiver);

        // A literal such as 'null' and a lambda have no type of their own, only that of the input.
        bool IsOpen(ExpressionSyntax value)
        {
            var info = model.GetTypeInfo(value, cancellationToken);
            var type = info.Type ?? info.ConvertedType;
            return ValueExpressionInspector.IsUnbound(type is null ? null : typeArguments?.Apply(type) ?? type)
                || UnboundValues.IsUncertain(model, value, cancellationToken);
        }
    }

    // On a method, only the answer 'true' proves a fact, and there is no 'When'. A method can replace the value that it
    // takes by reference, and C# can put the values for 'params' into a new array.
    private static IEnumerable<AttributeData> ReadProofs(IParameterSymbol input, KnownTypeSymbols symbols)
        => input.RefKind is RefKind.Ref or RefKind.Out || input.IsParams
            ? []
            : input
                .GetAttributes()
                .Where(attribute =>
                    (attribute.AttributeClass.IsDefinition(symbols.ProvesAttribute)
                        || attribute.AttributeClass.IsDefinition(symbols.ProvesNameAttribute))
                    && !DependsOnAnswer(attribute)
                );

    // The receiver of an extension block belongs to the block and not to a method.
    private static ISymbol ProofOwner(IParameterSymbol input, IMethodSymbol method)
        => input.ContainingSymbol is INamedTypeSymbol block ? block : method;

    private static (string Name, ITypeSymbol Type)? ReadFact(
        AttributeData attribute,
        ISymbol proofOwner,
        KnownTypeSymbols symbols,
        Compilation compilation,
        INamedTypeSymbol owner,
        MethodTypeArguments? typeArguments,
        bool readOpenWitnesses = false)
    {
        if (attribute.AttributeClass.IsDefinition(symbols.ProvesAttribute))
        {
            var type = attribute.AttributeClass!.TypeArguments[0];
            return ImportedStepContracts.For(compilation).CanNameCondition(type, owner)
                ? (GeneratedTypeNames.For(compilation).Format(type), type)
                : null;
        }
        if (OpenConditions.ReadName(attribute) is not { } name
            || OpenConditions.FindArgument(proofOwner, name) is not { } authored)
        {
            return null;
        }

        var argument = typeArguments?.Apply(authored) ?? authored;
        if (OpenConditions.FindFact(argument, compilation, owner) is { } fact)
        {
            return (fact, argument);
        }

        // A witness names the authored parameter, not the concrete fact of one call site.
        return readOpenWitnesses && SymbolExtensions.HasOpenType(argument, TypeParameterKind.Method)
            ? (GeneratedTypeNames.For(compilation).Format(argument, runtime: true), argument)
            : null;
    }

    private static TypedConstant? FindWhen(AttributeData attribute)
    {
        foreach (var argument in attribute.NamedArguments)
        {
            if (argument.Key == "When")
            {
                return argument.Value;
            }
        }
        return null;
    }
}
