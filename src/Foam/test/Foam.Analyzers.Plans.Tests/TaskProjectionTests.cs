using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class TaskProjectionTests
{
    private const string Header = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;

        [Step] public sealed partial record Read(int Id) { private int Execute() => Id; }
        public sealed record Item(int Id);
        public sealed class Allowed;
        [Step] public sealed partial record Check([Proves<Allowed>] Item Item)
        {
            private Result<Unit> Execute() => Ok();
        }
        [Step] public partial record Write([Requires<Allowed>] Item Item) { private int Execute() => Item.Id; }
        public sealed record Derived(Item Item) : Write(Item);
        [Step] public readonly partial record struct Plain(int Id) { private int Execute() => Id + 1; }

        """;

    [Theory]
    [InlineData("Task<Write>", "Task.FromResult(new Write(new Item(id)))", "FOAM205")]
    [InlineData("Task<Plain>", "Task.FromResult(new Plain(id))", "FOAM205")]
    [InlineData("Task<Derived>", "Task.FromResult(new Derived(new Item(id)))", "FOAM205")]
    [InlineData("Task<Write?>", "Task.FromResult<Write?>(new Write(new Item(id)))", "FOAM205")]
    [InlineData("Task<Plain?>", "Task.FromResult<Plain?>(new Plain(id))", "FOAM205")]
    [InlineData("Task<IStep<int>>", "Task.FromResult<IStep<int>>(new Plain(id))", "FOAM205")]
    [InlineData("Task<IStep<int>>", "Task.FromResult<IStep<int>>(new Write(new Item(id)))", "FOAM205,FOAM410")]
    [InlineData("ValueTask<Write>", "new ValueTask<Write>(new Write(new Item(id)))", "FOAM205")]
    [InlineData("ValueTask<Plain>", "new ValueTask<Plain>(new Plain(id))", "FOAM205")]
    [InlineData("ValueTask<Derived>", "new ValueTask<Derived>(new Derived(new Item(id)))", "FOAM205")]
    [InlineData("ValueTask<Plain?>", "new ValueTask<Plain?>(new Plain(id))", "FOAM205")]
    [InlineData("ValueTask<IStep<int>>", "new ValueTask<IStep<int>>(new Plain(id))", "FOAM205")]
    [InlineData("ValueTask<IStep<int>>", "new ValueTask<IStep<int>>(new Write(new Item(id)))", "FOAM205,FOAM410")]
    public async Task Analyze_Should_RejectTaskOfStep_When_MapUsesAMethodGroupOrLambda(
        string type,
        string value,
        string ids)
    {
        // arrange
        var source = $$"""
            [Step] public sealed partial record Job(int Id)
            {
                private IStep<int> Execute() => new Read(Id).Map($selector).Map(_ => 1);
                private static {{type}} Make(int id) => {{value}};
            }
            """;
        var expected = ids.Split(',');

        // act
        var group = await AnalyzeAsync(source.Replace("$selector", "Make", StringComparison.Ordinal));
        var lambda = await AnalyzeAsync(source.Replace("$selector", "id => Make(id)", StringComparison.Ordinal));

        // assert
        Assert.Equal(expected, group.Select(static issue => issue.Id));
        Assert.Equal(expected, lambda.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData("new Read(Id).Map(id => { return Make(id); }).Map(_ => 1)", "int")]
    [InlineData("new Read(Id).Map(id => { return default(ValueTask<Plain>); }).Map(_ => 1)", "int")]
    [InlineData("from id in new Read(Id) let work = Make(id) select id", "int")]
    [InlineData("from id in new Read(Id) select Make(id)", "Task<Plain>")]
    [InlineData("new Read(Id).Then(id => Ok(Make(id))).Map(_ => 1)", "int")]
    [InlineData("new Read(Id).Then(id => Provide(new Read(id), Make(id)))", "int")]
    public async Task Analyze_Should_RejectTaskOfStep_When_ACompositionUsesItAsData(string body, string result)
    {
        // arrange
        var task = Source(body, result, "Task<Plain>", "Task.FromResult(new Plain(id))");
        var valueTask = Source(
            body,
            result.Replace("Task<Plain>", "ValueTask<Write>", StringComparison.Ordinal),
            "ValueTask<Write>",
            "new ValueTask<Write>(new Write(new Item(id)))");

        // act
        var taskDiagnostics = await AnalyzeAsync(task);
        var valueTaskDiagnostics = await AnalyzeAsync(valueTask);

        // assert
        Assert.Equal("FOAM205", Assert.Single(taskDiagnostics).Id);
        Assert.Equal("FOAM205", Assert.Single(valueTaskDiagnostics).Id);

        static string Source(string body, string result, string type, string value)
            => $$"""
                [Step] public sealed partial record Job(int Id)
                {
                    private IStep<{{result}}> Execute() => {{body}};
                    private static {{type}} Make(int id) => {{value}};
                }
                """;
    }

    [Theory]
    [InlineData("Task<Plain>", "Task.FromResult(new Plain(Id))", "FOAM205")]
    [InlineData("ValueTask<Write>", "new ValueTask<Write>(new Write(new Item(Id)))", "FOAM205")]
    [InlineData("Task<IStep<int>>", "Task.FromResult<IStep<int>>(new Write(new Item(Id)))", "FOAM410")]
    [InlineData("ValueTask<IStep<int>>", "new ValueTask<IStep<int>>(new Write(new Item(Id)))", "FOAM410")]
    public async Task Analyze_Should_RejectTaskOfStep_When_ALeafReturnsItInOk(string type, string value, string id)
    {
        // arrange
        var source = $$"""
            [Step] public sealed partial record Job(int Id)
            {
                private Result<{{type}}> Execute() => Ok({{value}});
            }
            """;

        // act
        var diagnostics = await AnalyzeAsync(source);

        // assert
        Assert.Equal(id, Assert.Single(diagnostics).Id);
    }

    [Theory]
    [InlineData("new Read(Id).Map(id => Task.FromResult(new Write(new Item(id)))).Map(_ => 1)")]
    [InlineData("new Read(Id).Map(id => new ValueTask<IStep<int>>(new Write(new Item(id)))).Map(_ => 1)")]
    [InlineData("new Read(Id).Then(id => Ok(Task.FromResult(new Write(new Item(id))))).Map(_ => 1)")]
    [InlineData("from id in new Read(Id) let work = Task.FromResult(new Write(new Item(id))) select id")]
    public async Task Analyze_Should_ReportOnlyTheGuardedStep_When_ItIsCreatedInsideAProjection(string body)
    {
        // arrange
        var source = $$"""
            [Step] public sealed partial record Job(int Id)
            {
                private IStep<int> Execute() => {{body}};
            }
            """;

        // act
        var diagnostics = await AnalyzeAsync(source);

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal(("FOAM205", "new Write(new Item(id))"), (issue.Id, ReadSite(issue)));
    }

    [Fact]
    public async Task Analyze_Should_PointToTheTaskProjection_When_AnotherMapReadsItsResult()
    {
        // arrange
        const string source = """
            [Step] public sealed partial record Job(int Id)
            {
                private IStep<int> Execute() => new Read(Id).Map(Make).Map(task => task.Result).Map(_ => 1);
                private static Task<Plain> Make(int id) => Task.FromResult(new Plain(id));
            }
            """;

        // act
        var diagnostics = await AnalyzeAsync(source);

        // assert
        Assert.Equal(
            [("FOAM205", "Make"), ("FOAM205", "task.Result")],
            diagnostics.Select(static issue => (issue.Id, ReadSite(issue))));
        Assert.Equal(
            "'Make' creates an unexecuted step in 'Job'. 'Map' treats the 'Task<Plain>' as data. "
                + "Return the step itself instead of wrapping it in a task. Run it with 'from' or 'Then'."
                + DiagnosticMessages.Docs("FOAM205"),
            diagnostics[0].GetMessage());
    }

    [Theory]
    [InlineData("new Read(Id).Map(Make).Map(_ => 1)", "Task<int>", "Task.FromResult(id)")]
    [InlineData("new Read(Id).Map(id => Make(id)).Map(_ => 1)", "ValueTask<int>", "new(id)")]
    [InlineData("new Read(Id).Map(Make).Map(_ => 1)", "Task<Plain[]>", "Task.FromResult(new[] { new Plain(id) })")]
    [InlineData(
        "new Read(Id).Map(Make).Map(_ => 1)",
        "Task<Task<Plain>>",
        "Task.FromResult(Task.FromResult(new Plain(id)))")]
    [InlineData("new Read(Id).Map(id => Make(id)).Map(_ => 1)", "Task<Plain>", "new(id)")]
    public async Task Analyze_Should_AcceptData_When_TheTaskDoesNotDirectlyContainAStep(
        string body,
        string type,
        string value)
    {
        // arrange
        var customTask = value == "new(id)" && type == "Task<Plain>" ? "public sealed record Task<T>(int Id);" : "";
        var source = $$"""
            {{customTask}}
            [Step] public sealed partial record Job(int Id)
            {
                private IStep<int> Execute() => {{body}};
                private static {{type}} Make(int id) => {{value}};
            }
            """;

        // act
        var diagnostics = await AnalyzeAsync(source);

        // assert
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Analyze_Should_AcceptALeaf_When_ItsTaskRunsTheWork()
    {
        // arrange
        const string source = """
            [Step] public sealed partial record Job(int Id)
            {
                private async Task<int> Execute() => await Task.FromResult(Id);
            }
            """;

        // act
        var diagnostics = await AnalyzeAsync(source);

        // assert
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Analyze_Should_PreserveMissingChecks_When_ACompositionRunsTheGuardedStep()
    {
        // arrange
        const string source = """
            [Step] public sealed partial record Job(int Id)
            {
                private IStep<int> Execute() => new Read(Id).Then(id => new Write(new Item(id)));
            }
            """;

        // act
        var diagnostics = await AnalyzeAsync(source);

        // assert
        Assert.Equal("FOAM401", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public async Task Execute_Should_RunEveryStep_When_ThenLoopsOverAListOfSteps()
    {
        // arrange
        var library = new CompilationTest(
            """
            using Foam;
            [Step] public sealed partial record AddOne(int Id) { private int Execute() => Id + 1; }
            """,
            "Library",
            withImplementationOutput: true).Run();
        using var libraryImage = new MemoryStream();
        Assert.True(
            library.Output.Emit(libraryImage, cancellationToken: TestContext.Current.CancellationToken).Success);
        var run = new CompilationTest(
            Header
                + """
                [Step] public sealed partial record Job(int Id)
                {
                    private IStep<ImmutableArray<int>> Execute() => new Read(Id).Map(Make)
                        .Then(work => ForEach<AddOne, int>(work, step => step));
                    private static List<AddOne> Make(int id) => [new(id), new(id + 1)];

                    public static async Task<int[]> Probe()
                    {
                        var result = await StepRuntime.Default.RunAsync(Plan, new Job(4), default);
                        return [.. result.Value];
                    }
                }
                """,
            reference: MetadataReference.CreateFromImage(libraryImage.ToArray()),
            withImplementationOutput: true).Run();
        run.AssertValid();
        using var image = new MemoryStream();
        Assert.True(run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var loader = new AssemblyLoadContext(nameof(TaskProjectionTests), isCollectible: true);
        try
        {
            // act
            libraryImage.Position = image.Position = 0;
            loader.LoadFromStream(libraryImage);
            var job = loader.LoadFromStream(image).GetType("Job")!;
            var result = await (Task<int[]>)job.GetMethod("Probe")!.Invoke(null, null)!;
            var diagnostics = await run.AnalyzeAsync();

            // assert
            Assert.Equal([5, 6], result);
            Assert.Empty(diagnostics);
        }
        finally
        {
            loader.Unload();
        }
    }

    private static async Task<Diagnostic[]> AnalyzeAsync(string body)
    {
        var run = new CompilationTest(Header + body, withImplementationOutput: true).Run(allowAuthoredErrors: true);
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning));
        return await run.AnalyzeAsync();
    }

    private static string ReadSite(Diagnostic issue)
        => issue
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan);
}
