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

    [Theory]
    [InlineData("S.Open(S.Read(Left)).Then(left => new Application.Count(left - 1))")]
    [InlineData("(from left in S.Open(S.Read(Left)) from value in new Count(left - 1) select value)")]
    public async Task Link_Should_BindThePositionalConstructor_When_ALocalOperationRecurses(string continuation)
    {
        // arrange
        var test = CreateRecursiveTest("int Left", $"Left <= 0 ? Ok(0) : {continuation}");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal("int", GetSelectedParameterType(run.Output));
    }

    [Fact]
    public async Task Link_Should_RequireScope_When_TheOperationRecursesByConstructor()
    {
        // arrange
        var test = CreateRecursiveTest(
            "int Left",
            "Left <= 0 ? Ok(0) : S.Read(Left).Then(left => new Count(left - 1))");

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM501", Assert.Single(issues).Id);
    }

    [Fact]
    public async Task Link_Should_RequireInputCondition_When_TheOperationRecursesWithAnotherValue()
    {
        // arrange
        var test = CreateRecursiveTest(
            "[Requires<Writable>] int Left",
            "Left <= 0 ? Ok(0) : S.Open(S.Read(Left)).Then(left => new Count(left - 1))");

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM401", Assert.Single(issues).Id);
    }

    [Fact]
    public async Task Link_Should_RejectRecursion_When_TheOperationHasNoBaseCase()
    {
        // arrange
        var test = CreateRecursiveTest("int Left", "S.Open(S.Read(Left)).Then(left => new Count(left - 1))");

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM203", Assert.Single(issues).Id);
    }

    [Fact]
    public async Task Link_Should_RejectTheCopyConstructor_When_TheBoundArgumentIsTheStep()
    {
        // arrange
        var test = CreateRecursiveTest("int Left", "Left <= 0 ? Ok(0) : S.Keep(this).Then(count => new Count(count))");

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM216", Assert.Single(issues).Id);
    }

    private static string? GetSelectedParameterType(Compilation compilation)
    {
        var tree = compilation.SyntaxTrees.Single(t => t.FilePath == "Steps.cs");
        var site = tree.GetRoot().DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Single();
        return (compilation.GetSemanticModel(tree).GetSymbolInfo(site).Symbol as IMethodSymbol)?
            .OriginalDefinition.Parameters[0].Type.ToDisplayString();
    }

    private static CompilationTest CreateRecursiveTest(string inputs, string body)
        => new(
            $$"""
            using Foam;
            using static Foam.Flow;

            namespace Application;

            public sealed class Scope { public static Scope Instance { get; } = new(); }
            public sealed class Writable;

            public static partial class S
            {
                [Step, Requires<Scope>]
                public readonly partial record struct Read(int Left)
                {
                    private int Execute() => Left;
                }

                [Step]
                public sealed partial record Open<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Provide(Next, Scope.Instance);
                }

                [Step]
                public readonly partial record struct Keep<T>(T Value)
                {
                    private T Execute() => Value;
                }

                [Step]
                public sealed partial record Check([Ensures<Writable>] int Left)
                {
                    private static bool IsWritable([Proves<Writable>] int left) => left >= 0;

                    private IStep<Unit> Execute() => IsWritable(Left) ? Ok() : Error("unwritable");
                }
            }

            [Step]
            public sealed partial record Count({{inputs}})
            {
                private IStep<int> Execute() => {{body}};
            }
            """);
}
