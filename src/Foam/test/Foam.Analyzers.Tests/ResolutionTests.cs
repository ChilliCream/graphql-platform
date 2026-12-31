namespace Foam.Analyzers.Tests;

public class ResolutionTests
{
    private const string Declarations = """
        using Foam;
        using static Foam.Flow;
        namespace Alpha
        {
            public record Missing;
            [Step] public partial record Load(int Id) { private Result<int> Execute() => Error(new Missing()); }
        }
        namespace Beta
        {
            public record Deleted;
            [Step] public partial record Load(int Id) { private Result<int> Execute() => Error(new Deleted()); }
        }
        """;

    [Theory]
    [InlineData("Alias", "Alias", "Alpha.Missing")]
    [InlineData("Qualified", "global::Alpha.Missing", "Alpha.Missing")]
    [InlineData("Nested", "Nested<string>", "App.Read.Nested<string>")]
    [InlineData("ScopedNested", "Other.Nested<int>", "App.Other.Nested<int>")]
    public async Task Inspect_Should_BindExplicitErrorTypes_When_TheNameIsScoped(
        string caseName,
        string syntax,
        string expected)
    {
        // arrange
        var test = new CompilationTest(Declarations);
        test.Add($$"""
            using Foam;
            using Alias = Alpha.Missing;
            namespace App;
            public class Other { public record Nested<T>; }
            [Step] public partial record Read
            {
                public record Nested<T>;
                private Result<int> Execute() => Flow.Error(new {{syntax}}());
            }
            """, "Read.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var error = run.Output.GetTypeByMetadataName("App.Read+Error")!;
        Assert.Equal(
            [expected],
            error.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.ToDisplayString()));
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("StaticImport", "Load(Id)", "Alpha.Missing")]
    [InlineData("LocalFactory", "Steps.Load(Id)", "Beta.Deleted")]
    [InlineData("NamespaceAlias", "B.Steps.Load(Id)", "Beta.Deleted")]
    [InlineData("Global", "global::Beta.Steps.Load(Id)", "Beta.Deleted")]
    [InlineData("LocalConstructor", "new Load(Id)", "Beta.Deleted")]
    [InlineData("QualifiedConstructor", "new Alpha.Load(Id)", "Alpha.Missing")]
    public async Task Link_Should_UseTheDeclaredFactory_When_ShortNamesOverlap(
        string caseName,
        string expression,
        string expected)
    {
        // arrange
        var test = new CompilationTest(Declarations);
        test.Add($$"""
            using Foam;
            using static Alpha.Steps;
            using Other = Alpha.Steps;
            using B = Beta;
            namespace Beta;
            [Step] public partial record Request(int Id)
            {
                private IStep<int> Execute() => {{expression}};
            }
            """, "Query.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var error = run.Output.GetTypeByMetadataName("Beta.Request+Error")!;
        Assert.Equal(
            [expected],
            error.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.ToDisplayString()));
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Relative", "", "Alpha.Steps.Load(Id)", "Enclosing.Alpha.Near")]
    [InlineData("Global", "", "global::Alpha.Steps.Load(Id)", "Alpha.Missing")]
    [InlineData("StaticImport", "using static Alpha.Steps;", "Load(Id)", "Enclosing.Alpha.Near")]
    [InlineData("NamespaceAlias", "using Pick = Alpha;", "Pick.Steps.Load(Id)", "Enclosing.Alpha.Near")]
    public async Task Link_Should_FollowNamespaceLookup_When_ThePrefixIsRelative(
        string caseName,
        string imports,
        string expression,
        string expected)
    {
        // arrange
        var test = new CompilationTest(Declarations);
        test.Add($$"""
            using Foam;
            namespace Enclosing.Alpha
            {
                public record Near;
                [Step] public partial record Load(int Id) { private Result<int> Execute() => Flow.Error(new Near()); }
            }
            namespace Enclosing
            {
                {{imports}}
                [Step] public partial record Request(int Id)
                {
                    private IStep<int> Execute() => {{expression}};
                }
            }
            """, "Request.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var error = run.Output.GetTypeByMetadataName("Enclosing.Request+Error")!;
        Assert.Equal(
            [expected],
            error.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.ToDisplayString()));
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_UseTheNearerImport_When_ScopesOverlap()
    {
        // arrange
        var test = new CompilationTest(Declarations);
        test.Add("""
            using Foam;
            using static Alpha.Steps;
            namespace App;
            using static Beta.Steps;
            [Step] public partial record Read(int Id)
            {
                private IStep<int> Execute() => Load(Id);
            }
            """, "Read.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_PreferTheLocalFactory_When_TheCompilationAlreadyImportsAnotherStepsClass()
    {
        // arrange
        var library = new CompilationTest(Declarations, "Library").Run();
        var test = new CompilationTest("""
            using Foam;
            using Alpha;
            namespace App;
            public record Local;
            [Step] public partial record Load(int Id)
            {
                private Result<int> Execute() => Flow.Error(new Local());
            }
            [Step] public partial record Read(int Id)
            {
                private IStep<int> Execute() => Steps.Load(Id);
            }
            """, reference: library.EmitReference(true));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        await run.GetSnapshot(reference: library).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_RequestQualification_When_TwoFactoriesAreImported()
    {
        // arrange
        var test = new CompilationTest(Declarations);
        test.Add("""
            using Foam;
            using static Alpha.Steps;
            using static Beta.Steps;
            [Step] public partial record Request(int Id)
            {
                private IStep<int> Execute() => Load(Id);
            }
            """, "Request.cs");

        // act
        var result = test.Run();

        // assert
        Assert.Equal("FOAM202", Assert.Single(result.GeneratorDiagnostics).Id);
        await result.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Map")]
    [InlineData("Ok")]
    [InlineData("Then")]
    [InlineData("Retry")]
    public async Task Link_Should_RecognizeAQualifiedFactory_When_NameMatchesACombinator(string name)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            public record Gone;
            public static partial class S
            {
                [Step] public partial record {{name}}(int Id) { private Result<int> Execute() => Flow.Error(new Gone()); }
            }
            [Step] public partial record Read(int Id)
            {
                private IStep<int> Execute() => S.{{name}}(Id);
            }
            """);

        // act
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Empty(await result.AnalyzeAsync());
        await result.GetSnapshot(name).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
