namespace Foam.Analyzers.Tests;

public sealed class ImportedFactoryBindingTests
{
    private const string Library = """
        using Foam;
        namespace Library;
        public sealed record Denied;

        [Step] public sealed partial record Fetch(int Id)
        {
            private Result<int> Execute() => Flow.Error(new Denied());
        }

        [Step] public sealed partial record Carry<TValue>(IStep<TValue> Next, string Tag)
        {
            private IStep<TValue> Execute() => Steps.Fetch(0).Then(Next);
        }
        """;

    [Theory]
    [InlineData("Library.Steps.Fetch(1)")]
    [InlineData("Fetch(1)")]
    [InlineData("Flow.Ok(1).Then(Fetch)")]
    [InlineData("Flow.Ok(1).Then(Library.Steps.Fetch)")]
    [InlineData("Library.Steps.Carry(Flow.Ok(1), \"stable\")")]
    [InlineData("Flow.Ok(1).Carry(\"stable\")")]
    public async Task Link_Should_UseTheDeclaredContract_When_OneReferencedStepMatches(string expression)
    {
        // arrange
        var reference = new CompilationTest(Library, "FactoryLibrary").Run().EmitReference(metadataOnly: true);
        var test = new CompilationTest($$"""
            global using static Library.Steps;
            using Foam;
            using Library;
            namespace App;

            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => {{expression}};
            }
            """, reference: reference);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var error = run.Output.GetTypeByMetadataName("App.Run+Error");
        Assert.NotNull(error);
        Assert.Contains(
            error.GetUnionCaseFactories(),
            constructor =>
                constructor.Parameters is { Length: 1 } parameters
                && parameters[0].Type.ToDisplayString() == "Library.Denied");
    }

    [Fact]
    public async Task Analyze_Should_RefreshTheFinalCheck_When_ASeparateStepIsEditedAndRepaired()
    {
        // arrange
        var reference = new CompilationTest("""
            using Foam;
            namespace Library;
            [Step] public sealed partial record Fetch(object Value)
            {
                private Result<int> Execute() => Flow.Ok(1);
            }

            public static partial class Steps
            {
                public static Fetch Fetch(IStep<int> value) => new(42);
            }
            """, "FactoryLibrary").Run().EmitReference(metadataOnly: true);
        var test = new CompilationTest("""
            using Foam;
            namespace App;
            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => Library.Steps.Fetch(new Token());
            }
            """, reference: reference);
        const string token = """
            using Foam;
            namespace App;
            public sealed partial record Token
            {
                private Result<int> Execute() => Flow.Ok(1);
            }
            """;
        test.Add(token, "Token.cs");
        var before = test.Run();

        // act
        test.Replace("Token.cs", token.Replace("public sealed", "[Step] public sealed", StringComparison.Ordinal));
        var changed = test.Run();
        var fresh = test.RunFresh();
        test.Replace("Token.cs", token);
        var repaired = test.Run();

        // assert
        Assert.Empty(await before.AnalyzeAsync());
        Assert.Empty(await repaired.AnalyzeAsync());
        Assert.Equal("FOAM206", Assert.Single(await changed.AnalyzeAsync()).Id);
        Assert.Equal("FOAM206", Assert.Single(await fresh.AnalyzeAsync()).Id);
    }
}
