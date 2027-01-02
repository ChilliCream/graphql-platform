namespace Foam.Analyzers.Tests;

public sealed class ImportedFactoryBindingTests
{
    private const string Library = """
        using Foam;
        namespace Library;
        public sealed record Denied;

        public static partial class S
        {
            [Step] public sealed partial record Fetch(int Id)
            {
                private Result<int> Execute() => Flow.Error(new Denied());
            }

            [Step] public sealed partial record Carry<TValue>(IStep<TValue> Next, string Tag)
            {
                private IStep<TValue> Execute() => new Fetch(0).Then(Next);
            }
        }
        """;

    [Theory]
    [InlineData("Library.S.Fetch(1)")]
    [InlineData("Fetch(1)")]
    [InlineData("Flow.Ok(1).Then(Fetch)")]
    [InlineData("Flow.Ok(1).Then(id => Library.S.Fetch(id))")]
    [InlineData("Library.S.Carry(Flow.Ok(1), \"stable\")")]
    [InlineData("Flow.Ok(1).Carry(\"stable\")")]
    public async Task Link_Should_UseTheDeclaredContract_When_OneReferencedStepMatches(string expression)
    {
        // arrange
        var reference = new CompilationTest(Library, "FactoryLibrary").Run().EmitReference(metadataOnly: true);
        var test = new CompilationTest($$"""
            global using static Library.SExtensions;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Report_Should_RecommendTheGroup_When_AMethodGroupNamesTheGeneratedHolder(bool referenced)
    {
        // arrange
        const string source = """
            using Foam;
            using Library;
            namespace App;

            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => Flow.Ok(1).Then(SExtensions.Fetch);
            }
            """;
        var reference = referenced
            ? new CompilationTest(Library, "FactoryLibrary").Run().EmitReference(metadataOnly: true)
            : null;
        var test = new CompilationTest(source, reference: reference);
        if (!referenced)
        {
            test.Add(Library, "Library.cs");
        }

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM210", issue.Id);
        Assert.Equal(
            "'SExtensions.Fetch' in 'App.Run' does not name a known step. "
                + "No visible Foam factory matches 'SExtensions.Fetch'. "
                + "Call the intended '[Step]' record as '<Group>.<Step>(...)' or create it with 'new'. "
                + "Do not substitute an arbitrary helper that returns 'IStep<T>'. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam210 or docs/diagnostics/foam210.md in the Foam package.",
            issue.GetMessage());
        Assert.Equal("", issue.Properties["foam.fix"]);
    }

    [Fact]
    public async Task Analyze_Should_RefreshTheFinalCheck_When_ASeparateStepIsEditedAndRepaired()
    {
        // arrange
        var reference = new CompilationTest("""
            using Foam;
            namespace Library;
            public static partial class S
            {
                [Step] public sealed partial record Fetch(object Value)
                {
                    private Result<int> Execute() => Flow.Ok(1);
                }
            }

            public static partial class SExtensions
            {
                extension(S)
                {
                    public static S.Fetch Fetch(IStep<int> value) => new(42);
                }
            }
            """, "FactoryLibrary").Run().EmitReference(metadataOnly: true);
        var test = new CompilationTest("""
            using Foam;
            using Library;
            namespace App;
            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => S.Fetch(new Token());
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
