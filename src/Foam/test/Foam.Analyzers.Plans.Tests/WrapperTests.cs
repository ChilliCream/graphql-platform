using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class WrapperTests
{
    // These steps are compiled using only the core package.
    private const string Wrappers = """
        using Foam;

        namespace Extensions;

        public record Denied;
        public record Missing;
        public record Options<TCategory>;

        public static partial class S
        {
            [Step]
            public readonly partial record struct WithOptions<T, TCategory>(
                IStep<T> Work, Options<TCategory> Settings)
            {
                private IStep<T> Execute() => Work;
            }

            [Step]
            public sealed partial record Observe<T>(IStep<T> Inner)
            {
                private IStep<T> Execute() => Inner;
            }
        }
        """;

    private const string Client = """
        using Foam;
        using Extensions;
        using static Foam.Flow;
        using static Extensions.SExtensions;
        using static App.SExtensions;
        namespace App;

        public static partial class S
        {
            [Step] public partial record Find { private Result<int> Execute() => Error(new Missing()); }
            [Step] public partial record Store { private Result<int> Execute() => Error(new Missing()); }
        }

        """;

    [Theory]
    [InlineData("Fluent", "Find().WithOptions(new Options<Missing>())")]
    [InlineData("Factory", "WithOptions(Find(), new Options<Missing>())")]
    [InlineData("Named", "WithOptions(settings: new Options<Missing>(), work: Find())")]
    [InlineData("Nested", "Find().Observe().WithOptions(new Options<Missing>())")]
    [InlineData("UnrelatedCategory", "Find().WithOptions(new Options<Denied>())")]
    [InlineData("Write", "Store().WithOptions(new Options<Missing>())")]
    [InlineData("UnrelatedCategoryFactory", "WithOptions(Store(), new Options<Denied>())")]
    [InlineData("ObserveWrite", "Store().Observe()")]
    [InlineData("ObserveRead", "Observe(Find())")]
    [InlineData("ObjectCategory", "Find().WithOptions(new Options<object>())")]
    public async Task Link_Should_CheckUserDefinedWrappers_When_DefinedLocallyOrInAPackage(
        string caseName,
        string expression)
    {
        // arrange
        var producer = new CompilationTest(Wrappers, "Utilities").Run();
        producer.AssertValid();
        var source = Client + $$"""

            [Step]
            public partial record Run
            {
                private IStep<int> Execute() => {{expression}};
            }
            """;
        var local = new CompilationTest(source);
        local.Add(Wrappers, "Wrappers.cs");
        var imported = new CompilationTest(source, reference: producer.EmitReference(metadataOnly: true));

        // act
        var localResult = local.Run();
        var importedResult = imported.Run();
        var producerIssues = await producer.AnalyzeAsync();
        var localIssues = await localResult.AnalyzeAsync();
        var importedIssues = await importedResult.AnalyzeAsync();
        var compilerIssues = new[] { localResult, importedResult }
            .SelectMany(result => result.Output.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(d => d.Severity >= DiagnosticSeverity.Warning)
            .ToArray();

        // assert
        Assert.Empty(producerIssues.Concat(localIssues).Concat(importedIssues));
        Assert.Empty(compilerIssues);
        await localResult.GetSnapshot(caseName + "_Local", diagnostics: localIssues)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
        await importedResult.GetSnapshot(caseName + "_Imported", reference: producer, diagnostics: importedIssues)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_RebindNestedCalls_When_AWrapperArgumentChangesItsContract()
    {
        // arrange
        var test = new CompilationTest(Client);
        test.Add(Wrappers, "Wrappers.cs");
        test.Add("""
            using Foam;
            using Extensions;
            using static Extensions.SExtensions;
            using static App.SExtensions;
            [Step] public partial record Read
            {
                private IStep<int> Execute() => Observe(WithOptions(Find(), new Options<Missing>()));
            }
            """, "Read.cs");
        var before = test.Run();
        before.AssertValid();

        // act
        test.Replace(
            "Steps.cs",
            Client.Replace(
                "Find { private Result<int> Execute() => Error(new Missing())",
                "Find { private Result<int> Execute() => Error(new Denied())"));
        var after = test.Run();

        // assert
        Assert.Equal(1, after.Count("Foam.Bind.Root", IncrementalStepRunReason.Modified));
        after.AssertValid();
        var source = after.GetSource("Foam.Root.Read");
        Assert.Equal(test.RunFresh().GetSource("Foam.Root.Read"), source);
        await after.GetSnapshot(previous: before).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Check_Should_RetainChildErrors_When_AWrapperRunsInsideAStep()
    {
        // arrange
        var test = new CompilationTest(Client + """
            [Step] public partial record Read
            {
                private IStep<int> Execute() => Store().Observe();
            }
            """);
        test.Add(Wrappers, "Wrappers.cs");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Empty(issues);
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("ForwardedChild", "return await Next.RunAsync(context);")]
    [InlineData("SyntheticSuccess", "return Flow.Ok(default(T)!);")]
    [InlineData("DefaultResult", "return default;")]
    [InlineData("ReplacedOutcome", "var r = await Next.RunAsync(context); r = default; return r;")]
    [InlineData("WrongContext", "return await Next.RunAsync(default);")]
    [InlineData("ReassignedContext", "context = default; return await Next.RunAsync(context);")]
    [InlineData("AliasedChild", "var other = Next; return await other.RunAsync(context);")]
    [InlineData("SyntheticFailure", "var ignored = await Next.RunAsync(context); return Flow.Error(1);")]
    [InlineData("AliasedThis", "var other = this; return await other.Next.RunAsync(context);")]
    [InlineData("CapturedOutcome", "var r = await Next.RunAsync(context); void Change() => r = default; Change(); return r;")]
    public async Task Check_Should_RejectAWrapper_When_ItCannotGuaranteeTheChildOutcome(
        string caseName,
        string body)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using System.Threading.Tasks;
            [Step] public partial record Test<T>(IStep<T> Next)
            {
                private async ValueTask<Result<T>> Execute(StepContext context)
                {
                    {{body}}
                }
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM505", Assert.Single(issues).Id);
        await run.GetSnapshot(caseName, diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_UseTheDeclaredContract_When_AnApplicationDefinesTimeout()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            public static partial class S
            {
                [Step] public partial record Read { private Result<int> Execute() => Flow.Ok(0); }
                [Step] public partial record Timeout<T>(IStep<T> Next, int Count)
                {
                    private IStep<T> Execute() => Next;
                }
            }
            [Step] public partial record Run
            {
                private IStep<int> Execute() => S.Read().Timeout(10);
            }
            """);

        // act
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Empty(await result.AnalyzeAsync());
        await result.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Check_Should_RejectAFluentCollision_When_TheNameBelongsToACombinator()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            public static partial class S
            {
                [Step] public partial record Read { private Result<int> Execute() => Flow.Ok(0); }
                [Step] public partial record IfNull<T>(IStep<T> Next, int Count)
                {
                    private IStep<T> Execute() => Next;
                }
            }
            [Step] public partial record Run
            {
                private IStep<int> Execute() => S.Read().IfNull(10);
            }
            """);

        // act
        var result = test.Run();

        // assert
        Assert.Empty(result.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(d => d.Severity >= DiagnosticSeverity.Warning));
        var issues = await result.AnalyzeAsync();
        var rejected = Assert.Single(result.GeneratorDiagnostics, issue => issue.Id == "FOAM201");
        Assert.Equal("Run", rejected.Properties["foam.step"]);
        Assert.StartsWith("'Run' cannot compose 'S.Read().IfNull(10)'.", rejected.GetMessage());
        Assert.Equal("FOAM206", Assert.Single(issues, issue => issue != rejected).Id);
        await result.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Check_Should_RejectAnUnmarkedMethod_When_ItLooksLikeAWrapper()
    {
        // arrange
        var test = new CompilationTest(Client + """
            public static class Other
            {
                public static IStep<int> Surprise(this IStep<int> child) => Ok(0);
            }

            [Step] public partial record Run
            {
                private IStep<int> Execute() => Store().Surprise();
            }
            """);
        test.Add(Wrappers, "Wrappers.cs");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM201", "FOAM206"], issues.Select(issue => issue.Id).Order(StringComparer.Ordinal));
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
