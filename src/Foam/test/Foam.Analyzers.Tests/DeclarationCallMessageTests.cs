namespace Foam.Analyzers.Tests;

public sealed class DeclarationCallMessageTests
{
    [Theory]
    [InlineData(
        "Storage",
        "FOAM104",
        "[Step] partial record Job(int Id) { public int Id { get; } = Id; private Result<int> Execute() => Flow.Ok(Id); }")]
    [InlineData(
        "Input",
        "FOAM105",
        "[Step] readonly partial record struct Job(in int Id) { private Result<int> Execute() => Flow.Ok(Id); }")]
    [InlineData(
        "Reserved",
        "FOAM108",
        "class ItemsExtensions; public static partial class Items { "
            + "[Step] public sealed partial record Read { private int Execute() => 1; } }")]
    [InlineData(
        "Statements",
        "FOAM211",
        "[Step] partial record Job(int Id) { private IStep<int> Execute() { var next = Id +\n    1; return Flow.Ok(next); } }")]
    [InlineData(
        "Dynamic",
        "FOAM213",
        "[Step] partial record Job(dynamic Work) { private IStep<int> Execute() => Work; }")]
    [InlineData(
        "QueryClause",
        "FOAM219",
        "[Step] partial record Job { private IStep<int> Execute() => from n in Flow.Ok(1) orderby n select n; }")]
    [InlineData(
        "IfNull",
        "FOAM229",
        "[Step] partial record Job(string? Name) { private static Failure Missing() => Flow.Error(1); private IStep<string> Execute() => Flow.Ok<string?>(Name).IfNull(Missing); }")]
    [InlineData("Resource", "FOAM509", "[Step] partial record Job { private IStep<int> Execute() => Flow.Provide(Flow.Ok(1), missing); }")]
    [InlineData("Using", "FOAM510", "[Step] partial record Job { private static IStep<int> Work(int id) => Flow.Ok(id); private IStep<int> Execute() => Flow.Using(Flow.Ok(1), Work); }")]
    [InlineData("Cancellation", "FOAM511", "[Step] partial record Job { private static Failure Cancel() => Flow.Error(1); private IStep<int> Execute() => Flow.Provide(Flow.Ok(1), default, Cancel); }")]
    public async Task Generate_Should_ReportAOneLineMessageWithADocsPointer_When_TheDeclarationOrCallIsInvalid(
        string caseName, string id, string declaration)
    {
        // arrange
        var test = new CompilationTest("using Foam;\nnamespace App;\n" + declaration);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics, issue => issue.Id == id);
        Assert.DoesNotContain('\n', issue.GetMessage());
        Assert.EndsWith($"See https://chillicream.com/docs/foam/diagnostics/{id.ToLowerInvariant()} or docs/diagnostics/{id.ToLowerInvariant()}.md in the Foam package.",
            issue.GetMessage(), StringComparison.Ordinal);
        Assert.NotEmpty(issue.Properties["foam.step"]!);
        await run.GetSnapshot(caseName, diagnostics: [issue]).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_NameTheNestingLimit_When_ThePlanExceedsIt()
    {
        // arrange
        var expression = string.Concat(Enumerable.Repeat("true ? ", 129)) + "Flow.Ok(1)"
            + string.Concat(Enumerable.Repeat(" : Flow.Ok(2)", 129));
        var test = new CompilationTest("using Foam; [Step] partial record Job { private IStep<int> Execute() => " + expression + "; }");

        // act
        var run = test.Run();

        // assert
        var issues = run.GeneratorDiagnostics.Where(static issue => issue.Id == "FOAM218").ToArray();
        Assert.NotEmpty(issues);
        Assert.All(issues, static issue => Assert.Contains("reaches depth '128'", issue.GetMessage(), StringComparison.Ordinal));
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
