using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

internal static class UnionCaseSymbols
{
    public static IEnumerable<IMethodSymbol> GetUnionCaseFactories(this INamedTypeSymbol union)
        => Assert.Single(union.GetTypeMembers("IUnionMembers")).GetMembers("Create").OfType<IMethodSymbol>();
}
