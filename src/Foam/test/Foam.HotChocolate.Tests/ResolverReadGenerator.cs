using Foam.Analyzers.Generators;
using Microsoft.CodeAnalysis;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// Looks for resolvers as the generator of Foam does, and writes nothing. Roslyn tracks only steps that lead to an
/// output, and the generator of Foam has none in a project without resolvers.
/// </summary>
internal sealed class ResolverReadGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
        => context.RegisterSourceOutput(HotChocolateGenerator.FindResolvers(context), static (_, _) => { });
}
