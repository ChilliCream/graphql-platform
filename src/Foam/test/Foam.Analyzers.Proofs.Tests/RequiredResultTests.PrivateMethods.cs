namespace Foam.Analyzers.Tests;

public sealed partial class RequiredResultTests
{
    private const string GenericLoad = "private IStep<T> Part<T>(T value) => Items.LoadTyped<T>(value);";

    private const string GenericCheck = """
        private IStep<T> Verify<T>(T value)
            => IsAuthorized(value) ? Ok(value) : Error(new Denied());

        private static bool IsAuthorized<T>([Proves<Authorized>] T value) => value is not null;
        """;

    [Fact]
    public async Task Analyze_Should_NameTheUncheckedCall_When_OnlyOneGenericConstructionChecksItsResult()
    {
        // arrange
        var test = CreateGenericLookup("Part<Item>(Other).Then(item => Verify<Item>(item)).Then(_ => Part<int>(7))");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM411", issue.Id);
        Assert.Equal("Items.LoadTyped<T>(value)", Text(run, issue.Location));
        Assert.Equal("Part<int>(7)", Text(run, Assert.Single(issue.AdditionalLocations)));
    }

    [Fact]
    public async Task Analyze_Should_AcceptBothCalls_When_EachGenericConstructionChecksItsResult()
    {
        // arrange
        var test = CreateGenericLookup(
            "Part<Item>(Other).Then(item => Verify<Item>(item)).Then(_ => Part<int>(7).Then(value => Verify<int>(value)))");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Analyze_Should_AcceptTheLookup_When_AGenericPrivateMethodProvesItsResultCondition()
    {
        // arrange
        var test = Create("Item", "Items.Load(1).Then(item => Verify<Item>(item))", GenericCheck);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Analyze_Should_ReportUncheckedResult_When_AResultHelperReturnsTheValueWithoutCheckingIt()
    {
        // arrange
        var test = Create(
            "Item",
            "Items.Load(1).Then(item => ReturnValue<Item>(item))",
            "private static Result<T> ReturnValue<T>(T value) => Ok(value);");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM411", issue.Id);
        Assert.Equal("Items.Load(1)", Text(run, issue.Location));
    }

    private static CompilationTest CreateGenericLookup(string body)
    {
        var test = Create("int", body, GenericLoad + "\n" + GenericCheck);
        test.Add(
            """
            using Foam;
            namespace Example;

            public static partial class Items
            {
                [Step] public sealed partial record LoadTyped<T>(T Value)
                {
                    [return: Requires<Authorized>]
                    private T Execute() => Value;
                }
            }
            """,
            "GenericLookup.cs");
        return test;
    }
}
