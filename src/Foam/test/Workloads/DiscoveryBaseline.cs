using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Workloads;

internal sealed class DiscoveryBaseline : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var found = context.SyntaxProvider.ForAttributeWithMetadataName(
            "Foam.StepAttribute",
            static (node, _) => node is TypeDeclarationSyntax,
            static (item, _) => item.TargetSymbol.Name);
        context.RegisterSourceOutput(found.Collect(), (spc, items) =>
            spc.AddSource("Step.cs", "// " + items.Length));
    }
}
