using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class ConstructorRebindingTests
{
    private const string Application = """
        using Foam;
        using static Foam.Flow;

        namespace Application;

        public static partial class S
        {
            [Step]
            public partial record Leaf
            {
                private Result<int> Execute() => Ok(42);
            }
        }

        [Step]
        public partial record Root
        {
            private IStep<int> Execute() => CONSTRUCTION;
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_BindThePositionalConstructor_When_AChildFactoryIsGenerated(bool useReference)
    {
        // arrange
        const string declarations = """
            using Foam;
            using static Foam.Flow;

            namespace Wrappers;

            [Step]
            public partial record Wrap(IStep<int> Next)
            {
                private IStep<int> Execute() => Next;
            }
            """;
        var source = Application.Replace("CONSTRUCTION", "new Wrappers.Wrap(S.Leaf())", StringComparison.Ordinal);
        var producer = new CompilationTest(declarations, "WrapperLibrary").Run();
        var test = new CompilationTest(source,
            reference: useReference ? producer.EmitReference(metadataOnly: true) : null);
        if (!useReference)
        {
            test.Add(declarations, "Wrappers.cs");
        }

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal("Foam.IStep<int>", GetSelectedParameterType(run.Output));
        await run.GetSnapshot(useReference ? "Imported" : "Local", reference: useReference ? producer : null)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    private static string? GetSelectedParameterType(Compilation compilation)
    {
        var tree = compilation.SyntaxTrees.Single(t => t.FilePath == "Steps.cs");
        var site = tree.GetRoot().DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Single();
        return (compilation.GetSemanticModel(tree).GetSymbolInfo(site).Symbol as IMethodSymbol)?
            .OriginalDefinition.Parameters[0].Type.ToDisplayString();
    }
}
