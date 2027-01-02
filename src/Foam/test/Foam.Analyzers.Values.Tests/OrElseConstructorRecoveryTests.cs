using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class OrElseConstructorRecoveryTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;
        namespace Domain;

        public sealed record Missing;
        public sealed record Plain(int Value);
        public sealed class Ready;

        [Step] public sealed partial record Stage(int Value)
        {
            private Result<int> Execute() => Value < 0 ? Error(new Missing()) : Ok(Value);
        }

        [Step] public sealed partial record Echo<T>(T Value)
        {
            private T Execute() => Value;
        }

        [Step] public sealed partial record Guarded([Requires<Ready>] int Value)
        {
            private int Execute() => Value;
        }

        [Step] public sealed partial record Check([Proves<Ready>] int Value)
        {
            private void Execute() { }
        }

        public static partial class Group
        {
            [Step] public sealed partial record Recover(int Value)
            {
                private int Execute() => Value;
            }

            [Step] public sealed partial record Hold<T>(IStep<T> Child)
            {
                private IStep<T> Execute() => Child;
            }
        }
        """;

    [Theory]
    [InlineData("OrElse(error => error switch { Missing => new Stage(7), _ => error })", 7)]
    [InlineData("OrElse(_ => Id > 0 ? new Stage(8) : new Stage(0))", 8)]
    [InlineData("OrElse(_ => new Stage(9))", 9)]
    [InlineData("OrElse(error => error switch { Missing => new Group.Recover(10), _ => error })", 10)]
    [InlineData("OrElse(_ => new Echo<int>(11))", 11)]
    [InlineData("OrElse(_ => new Group.Hold<int>(new Stage(12)))", 12)]
    [InlineData("OrElse(error => error switch { Missing => Domain.Group.Recover(13), _ => error })", 13)]
    public async Task Run_Should_ReturnTheFallbackValue_When_AHandlerCreatesAStep(string handler, int value)
    {
        // arrange
        var test = Caller($"new Stage(-1).{handler}");

        // act
        var run = test.Run();
        run.AssertValid();
        var actual = await ExecuteAsync(run);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(value, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ReturnTheFallbackValue_When_TheHandlerCreatesAReferencedStep(bool metadata)
    {
        // arrange
        var library = new CompilationTest(Library, "Library", withImplementationOutput: true).Run();
        library.AssertValid();
        var reference = metadata ? library.EmitReference(metadataOnly: true) : library.Output.ToMetadataReference();
        var test = Caller(
            "new Stage(-1).OrElse(error => error switch { Missing => new Group.Recover(7), _ => error })",
            reference: reference);

        // act
        var run = test.Run();
        run.AssertValid();
        var actual = await ExecuteAsync(run, library);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(7, actual);
    }

    [Theory]
    [InlineData("OrElse(_ => new Echo<string>(\"bad\"))")]
    [InlineData("OrElse(_ => new Plain(7))")]
    [InlineData("OrElse(error => error switch { Missing => new Echo<string>(\"bad\"), _ => new Stage(7) })")]
    [InlineData("OrElse(_ => new(7))")]
    public async Task Link_Should_RejectTheArm_When_TheFallbackCannotReturnTheSourcesValueType(string handler)
    {
        // arrange
        var test = Caller($"new Stage(-1).{handler}");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Contains(
            issues.Concat(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)),
            issue =>
                issue.Id == "FOAM308"
                || issue.Id.StartsWith("CS", StringComparison.Ordinal) && issue.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task Link_Should_RequireTheCondition_When_TheHandlerCreatesAGuardedStep()
    {
        // arrange
        var test = Caller("new Stage(-1).OrElse(_ => new Guarded(Id))");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(await run.AnalyzeAsync()).Id);
    }

    [Fact]
    public async Task Run_Should_ReturnTheFallbackValue_When_TheFOAM304SuggestionIsAppliedVerbatim()
    {
        // arrange
        var broad = Caller("new Stage(-1).OrElse(new Stage(7))").Run();
        var issue = Assert.Single(await broad.AnalyzeAsync());
        Assert.Equal("FOAM304", issue.Id);
        var fix = issue.Properties["foam.fix"]!;
        Assert.Contains("=> new Stage(7)", fix, StringComparison.Ordinal);
        var test = Caller(fix);

        // act
        var run = test.Run();
        run.AssertValid();
        var value = await ExecuteAsync(run);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(7, value);
    }

    [Fact]
    public async Task Run_Should_ReturnTheFallbackValue_When_AnOrdinaryHandlerUsesABlock()
    {
        // arrange
        var test = Caller("new Stage(-1).OrElse(_ => { return new Stage(7); })", inPlan: false);

        // act
        var run = test.Run();
        run.AssertValid();
        var value = await ExecuteAsync(run);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(7, value);
    }

    [Fact]
    public async Task Link_Should_RejectTheHandler_When_ThePlanUsesABlockBody()
    {
        // arrange
        var test = Caller("new Stage(-1).OrElse(_ => { return new Stage(7); })");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM201", Assert.Single(await run.AnalyzeAsync()).Id);
    }

    [Fact]
    public async Task Analyze_Should_ReportFOAM307_When_MapErrorReturnsANewStep()
    {
        // arrange
        var test = Caller("new Stage(-1).MapError(_ => new Stage(7))");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM307", Assert.Single(await run.AnalyzeAsync()).Id);
    }

    private static CompilationTest Caller(string expression, MetadataReference? reference = null, bool inPlan = true)
    {
        var step = inPlan
            ? $$"""
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => {{expression}};
                }
                """
            : "";
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using Domain;
            namespace App;
            {{step}}
            public static class Probe
            {
                public static async Task<int> ExecuteAsync()
                    => (await new StepExecutor().ExecuteAsync({{(inPlan ? "new Run(7)" : expression)}})).Value;
            }
            """,
            reference: reference,
            withImplementationOutput: true);
        if (reference is null)
        {
            test.Add(Library, "Domain.cs");
        }
        return test;
    }

    private static async Task<int> ExecuteAsync(RunResult run, RunResult? library = null)
    {
        var context = new AssemblyLoadContext(nameof(OrElseConstructorRecoveryTests), isCollectible: true);
        try
        {
            if (library is not null)
            {
                Load(library, context);
            }
            var probe = Load(run, context).GetType("App.Probe", throwOnError: true)!;
            return await Assert.IsType<Task<int>>(
                probe.GetMethod("ExecuteAsync")!.Invoke(null, null),
                exactMatch: false);
        }
        finally
        {
            context.Unload();
        }
    }

    private static Assembly Load(RunResult run, AssemblyLoadContext context)
    {
        using var image = new MemoryStream();
        var emitted = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        image.Position = 0;
        return context.LoadFromStream(image);
    }
}
