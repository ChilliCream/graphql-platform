using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Reads the proofs of a leaf that depend on its answer.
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
        Func<AttributeData, string?> writeFact)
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
                    skipErrorTypes: true);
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
