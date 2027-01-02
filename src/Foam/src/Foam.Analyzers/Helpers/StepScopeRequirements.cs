using Foam.Analyzers.Analysis;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Helpers;

internal static class StepScopeRequirements
{
    public static IEnumerable<(INamedTypeSymbol Owner, AttributeData Attribute)> Read(
        INamedTypeSymbol step,
        KnownTypeSymbols symbols)
    {
        HashSet<ITypeSymbol>? seen = null;
        for (var owner = step; owner is not null; owner = owner.ContainingType)
        {
            // Requirements on a step belong to its call contract, not to the types it contains.
            if (!SymbolEqualityComparer.Default.Equals(owner, step) && owner.HasAttribute(symbols.StepAttribute))
            {
                continue;
            }

            foreach (var attribute in owner.GetAttributes())
            {
                if (attribute.AttributeClass is { } type
                    && type.IsDefinition(symbols.RequiresAttribute)
                    && !AnswerProofInspector.DependsOnAnswer(attribute)
                    && (seen ??= [with(SymbolEqualityComparer.Default)]).Add(type.TypeArguments[0]))
                {
                    yield return (owner, attribute);
                }
            }
        }
    }
}
