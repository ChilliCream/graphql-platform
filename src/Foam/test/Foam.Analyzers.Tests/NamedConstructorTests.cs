using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class NamedConstructorTests
{
    private const string Application = """
        using Foam;
        using static Foam.Flow;

        namespace Application;

        public static partial class S
        {
            [Step]
            public partial record Child
            {
                private Result<int> Execute() => Ok(42);
            }
        }

        [Step]
        public partial record Run
        {
            private IStep<int> Execute() => new Wrappers.Wrap(ARGUMENT);
        }
        """;

    [Fact]
    public async Task Link_Should_CarryTheCheckedInput_When_NamedArgumentsAreReordered()
    {
        // arrange
        const string declarations = """
            using Foam;
            using static Foam.Flow;

            namespace Wrappers;

            public record Writable;

            public static partial class S
            {
                [Step]
                public sealed partial record Check([Ensures<Writable>] int Item)
                {
                    private static bool IsWritable([Proves<Writable>] int item) => true;

                    private IStep<Unit> Execute() => IsWritable(Item) ? Ok() : Error("unchecked");
                }

                [Step]
                public partial record Save([Requires<Writable>] int Item)
                {
                    private Result<int> Execute() => Ok(Item);
                }
            }

            [Step]
            public partial record Wrap(IStep<int> Next, int Item)
            {
                private IStep<int> Execute() => S.Check(Item).Then(_ => Next);
            }
            """;
        var source = ("using Wrappers;\n" + Application)
            .Replace("record Run", "record Run(int Item)", StringComparison.Ordinal)
            .Replace(
                "Wrap(ARGUMENT)",
                "Wrap(Item: Item, Next: new S.Child()).Then(_ => Wrappers.S.Save(Item))",
                StringComparison.Ordinal);
        var test = new CompilationTest(source);
        test.Add(declarations, "Wrap.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(("Next", "Foam.IStep<int>"), GetSelectedParameter(run.Output));
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("LocalReordered", false, "Bonus: 5, Next: new S.Child()")]
    [InlineData("ImportedReordered", true, "Bonus: 5, Next: new S.Child()")]
    [InlineData("LocalOptional", false, "Next: new S.Child()")]
    [InlineData("ImportedOptional", true, "Next: new S.Child()")]
    [InlineData("LocalPositional", false, "new S.Child(), 5")]
    [InlineData("ImportedPositional", true, "new S.Child(), 5")]
    [InlineData("LocalFactoryPositional", false, "S.Child(), 5")]
    [InlineData("ImportedFactoryPositional", true, "S.Child(), 5")]
    [InlineData("LocalFactoryNamed", false, "Bonus: 5, Next: S.Child()")]
    [InlineData("ImportedFactoryNamed", true, "Bonus: 5, Next: S.Child()")]
    public async Task Link_Should_BindThePositionalConstructor_When_AReadonlyStructTakesAGeneratedChild(
        string caseName,
        bool useReference,
        string arguments)
    {
        // arrange
        const string declarations = """
            using Foam;

            namespace Wrappers;

            [Step]
            public readonly partial record struct Wrap(IStep<int> Next, int Bonus = 0)
            {
                private IStep<int> Execute() => Next;
            }
            """;
        var producer = new CompilationTest(declarations, "WrapperLibrary").Run();
        var source = Application.Replace("ARGUMENT", arguments, StringComparison.Ordinal);
        var test = new CompilationTest(source,
            reference: useReference ? producer.EmitReference(metadataOnly: true) : null);
        if (!useReference)
        {
            test.Add(declarations, "Wrap.cs");
        }

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(("Next", "Foam.IStep<int>"), GetSelectedParameter(run.Output));
        await run.GetSnapshot(caseName, reference: useReference ? producer : null)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    private static (string Name, string Type) GetSelectedParameter(Compilation compilation)
    {
        var constructor = (IMethodSymbol)GetConstructorInfo(compilation).Symbol!;
        var parameter = constructor.Parameters[0];
        return (parameter.Name, parameter.Type.ToDisplayString());
    }

    private static SymbolInfo GetConstructorInfo(Compilation compilation)
    {
        var creation = GetConstructorCreation(compilation);
        return compilation.GetSemanticModel(creation.SyntaxTree).GetSymbolInfo(creation);
    }

    private static ObjectCreationExpressionSyntax GetConstructorCreation(Compilation compilation)
        => compilation.SyntaxTrees.Single(static tree => tree.FilePath == "Steps.cs").GetRoot()
            .DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
            .Single(static site => site.Type is QualifiedNameSyntax { Right.Identifier.ValueText: "Wrap" });
}
