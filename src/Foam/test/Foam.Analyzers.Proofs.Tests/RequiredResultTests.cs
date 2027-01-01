using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class RequiredResultTests
{
    private const string Steps = """
        using System.Collections.Immutable;
        using Foam;
        using Foam.Resilience;
        using static Foam.Flow;
        using static Foam.Resilience.Schedule;

        namespace Example;

        public sealed record Item(int Id);
        public sealed record Missing;
        public sealed record Denied;
        public sealed class Authorized;
        public sealed class Active;

        public static partial class Items
        {
            [Step]
            public sealed partial record Load(int Id)
            {
                [return: Requires<Authorized>]
                private Result<Item> Execute() => Id > 0 ? Ok(new Item(Id)) : Error(new Missing());
            }

            [Step]
            public sealed partial record LoadRequired(int Id)
            {
                [return: Requires<Authorized>]
                private Item Execute() => new(Id);
            }

            [Step]
            public sealed partial record LoadActive(int Id)
            {
                [return: Requires<Authorized>, Requires<Active>]
                private Item Execute() => new(Id);
            }

            [Step]
            public sealed partial record Check([Ensures<Authorized>] Item Item)
            {
                private IStep<Unit> Execute() => IsAllowed(Item) ? Ok() : Error(new Denied());
                private static bool IsAllowed([Proves<Authorized>] Item item) => item.Id > 0;
            }

            [Step]
            public sealed partial record Write([Requires<Authorized>] Item Item)
            {
                private Item Execute() => Item;
            }
        }

        public static partial class Operators
        {
            [Step]
            public sealed partial record OrNull<T>(IStep<T> Next) where T : class
            {
                private IStep<T?> Execute() => Next.Map(value => (T?)value).OrElse(_ => Ok<T?>(null));
            }

            [Step]
            public sealed partial record Substitute(IStep<Item> Next)
            {
                private IStep<Item> Execute() => Next.Map(item => new Item(item.Id));
            }
        }

        """;

    [Theory]
    [InlineData("Item", "from item in Items.Load(1) where Items.Check(item) select item")]
    [InlineData("Item", "Items.Load(1).Do(item => Items.Check(item))")]
    [InlineData("Item", "from v in Items.Load(1) from _ in Items.Check(v) select v")]
    [InlineData("Unit", "Items.Load(1).Then(item => Items.Check(item))")]
    [InlineData("Item", "from item in Items.Load(1) let alias = item where Items.Check(alias) select item")]
    [InlineData(
        "Item",
        "Items.Load(1).Then(item => item is { } alias ? Ok(Items.Check(alias).Map(_ => item))"
            + " : Error(new Missing()))")]
    [InlineData("Item?", "Operators.OrNull(Items.Load(1).Do(item => Items.Check(item)))")]
    [InlineData("Item", "(Flag ? Ok(Items.Load(1)) : Ok(Items.Load(2))).Do(item => Items.Check(item))")]
    [InlineData(
        "Item",
        "Items.Load(1).Then(item => Flag ? Ok(Items.Check(item).Map(_ => item))"
            + " : Ok(Items.Check(item).Map(_ => item)))")]
    [InlineData("Item", "Items.Load(1).OrElse(_ => Ok(Items.Load(2))).Do(item => Items.Check(item))")]
    [InlineData(
        "Unit",
        "WhenAll(Items.Load(1), Items.Load(2))" + ".Then((a, b) => Items.Check(a).Then(_ => Items.Check(b)))")]
    [InlineData("Item", "Items.Load(1).Retry(On<Missing>(Recurs(1))).Do(item => Items.Check(item))")]
    [InlineData("ImmutableArray<Item>", "ForEach(new[] { 1 }, id => Items.Load(id).Do(item => Items.Check(item)))")]
    [InlineData("Item", "Part().Do(item => Items.Check(item))", "private IStep<Item> Part() => Items.Load(1);")]
    [InlineData("Item", "Items.Load(1)", "", "[return: Requires<Authorized>]")]
    [InlineData(
        "Unit",
        "ForEach(new[] { 1, 2 }, id => Items.Load(id))" + ".Then(items => ForEach(items, item => Items.Check(item)))")]
    [InlineData(
        "Unit",
        "(Flag ? Ok(ForEach(new[] { 1 }, id => Items.Load(id)))"
            + " : Ok(ForEach(new[] { 2 }, id => Items.Load(id))))"
            + ".Then(items => ForEach(items, item => Items.Check(item)))")]
    [InlineData(
        "Item",
        "Items.Load(1).Do(item => Items.Check(item)).OrElse(error => error switch"
            + " { Denied => Error(new Denied()), _ => Ok(Other) })")]
    [InlineData("Item", "Items.Load(1).Do(item => Items.Check(item)).OrElse(_ => Ok(Other))")]
    [InlineData(
        "Item",
        "Items.Load(1).Do(item => Items.Check(item)).Timeout(System.TimeSpan.FromSeconds(1)).OrElse(_ => Ok(Other))")]
    [InlineData(
        "(Item, Item)",
        "WhenAll(Items.Load(1), Items.Check(Other))"
            + ".Then((a, b) => Items.Check(a).Map(_ => (a, Other))).OrElse(_ => Ok((Other, Other)))")]
    [InlineData("Item", "new Forwarded().Do(item => Items.Check(item))")]
    [InlineData("Item", "new AlreadyChecked()")]
    [InlineData(
        "Item",
        "Items.Load(1).Then(item => IsAllowed(item) ? Ok(item) : Error(new Denied()))",
        "private static bool IsAllowed([Proves<Authorized>] Item item) => item.Id > 0;")]
    [InlineData(
        "Item",
        "Items.Load(1).Then(item => Flag ? Ok(Items.Check(item).Map(_ => item))" + " : Error(new Missing()))")]
    public async Task Analyze_Should_AcceptPlan_When_EverySuccessfulPathChecksOrForwardsTheResult(
        string type,
        string body,
        string members = "",
        string attribute = "")
    {
        // arrange
        var test = Create(type, body, members, attribute);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(diagnostics);
        run.AssertValid();
    }

    [Theory]
    [InlineData("Item", "Items.Load(1)", "Items.Load(1)")]
    [InlineData("Item", "from v in Items.Load(1) from _ in Items.Check(v).OrElse(_ => Ok()) select v", "Items.Load(1)")]
    [InlineData("int", "from item in Items.Load(1) select item.Id", "Items.Load(1)")]
    [InlineData("int", "Items.Load(1).Map(item => item.Id)", "Items.Load(1)")]
    [InlineData("Item", "Items.Load(1).Do(_ => Items.Check(Other))", "Items.Load(1)")]
    [InlineData("Item", "Items.Check(Other).Then(_ => Items.Load(1))", "Items.Load(1)")]
    [InlineData(
        "Item",
        "Items.Load(1).Then(item => Flag ? Ok(Items.Check(item).Map(_ => item)) : Ok(item))",
        "Items.Load(1)",
        "Ok(item)")]
    [InlineData("Item", "Flag ? Ok(Items.Load(1)) : Ok(Other)", "Items.Load(1)", "Items.Load(1)")]
    [InlineData("ImmutableArray<Item>", "ForEach(new[] { 1 }, id => Items.Load(id))", "Items.Load(id)")]
    [InlineData("Item?", "Operators.OrNull(Items.Load(1))", "Items.Load(1)")]
    [InlineData("Item", "Operators.Substitute(Items.Load(1)).Do(item => Items.Check(item))", "Items.Load(1)")]
    [InlineData(
        "Item",
        "Items.Load(1).Then(item => Items.Check(item).OrElse(_ => Ok()).Map(_ => item))",
        "Items.Load(1)")]
    [InlineData("Item", "Items.LoadActive(1).Do(item => Items.Check(item))", "Items.LoadActive(1)", null, "Active")]
    [InlineData("Item", "new Forwarded()", "new Forwarded()")]
    [InlineData("int", "Ok(0).Finally(Items.LoadRequired(1).Map(_ => default(Unit)))", "Items.LoadRequired(1)")]
    [InlineData(
        "Item",
        "Using(Ok(Other), item => Ok(item), _ => Items.LoadRequired(1).Map(_ => default(Unit)))",
        "Items.LoadRequired(1)")]
    [InlineData(
        "Item?",
        "Items.Load(1).Then(item => Operators.OrNull(Items.Check(item).Map(_ => item)))",
        "Items.Load(1)")]
    [InlineData(
        "Unit",
        "ForEach(new[] { 1, 2 }, id => Items.Load(id))" + ".Then(items => ForEach(items, item => Items.Check(Other)))",
        "Items.Load(id)")]
    [InlineData(
        "Item",
        "Items.Load(1).Then(item => Items.Check(item).Then(_ => Items.Load(0).Do(other => Items.Check(other)))"
            + ".OrElse(error => error switch { Denied => error, _ => Ok(Other) }).Map(_ => item))",
        "Items.Load(1)")]
    public async Task Analyze_Should_ReportUncheckedResult_When_APathSucceedsWithoutTheCheck(
        string type,
        string body,
        string call,
        string? path = null,
        string condition = "Authorized")
    {
        // arrange
        var test = Create(type, body);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var error = Assert.Single(diagnostics);
        Assert.Equal("FOAM411", error.Id);
        Assert.Equal(call, Text(run, error.Location));
        Assert.Equal("global::Example." + condition, error.Properties["foam.fact"]);
        if (path is not null)
        {
            Assert.Equal(path, Text(run, Assert.Single(error.AdditionalLocations)));
        }
    }

    [Theory]
    [InlineData("Unit", "default")]
    [InlineData("void", "System.GC.KeepAlive(null)")]
    [InlineData("Result<Unit>", "Ok()")]
    [InlineData("IStep<Unit>", "Ok()")]
    [InlineData("System.Threading.Tasks.Task", "System.Threading.Tasks.Task.CompletedTask")]
    public async Task Analyze_Should_RejectReturnRequirement_When_ExecuteReturnsNoValue(string type, string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            public sealed class Authorized;
            [Step]
            public sealed partial record NoValue
            {
                [return: Requires<Authorized>]
                private {{type}} Execute() => {{body}};
            }
            """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM405", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public async Task Analyze_Should_NameTheUncheckedCall_When_OnlyOnePrivateCallChecksTheResult()
    {
        // arrange
        var test = Create(
            "Item",
            "Part(1).Do(item => Items.Check(item)).Then(_ => Part(2))",
            "private IStep<Item> Part(int id) => Items.Load(id);");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var error = Assert.Single(diagnostics);
        Assert.Equal("FOAM411", error.Id);
        Assert.Equal("Items.Load(id)", Text(run, error.Location));
        Assert.Equal("Part(2)", Text(run, Assert.Single(error.AdditionalLocations)));
    }

    [Fact]
    public async Task Analyze_Should_ReportOnce_When_TwoPrivateCallsLeaveTheSameLookupUnchecked()
    {
        // arrange
        var test = Create("Item", "Part(1).Then(_ => Part(2))", "private IStep<Item> Part(int id) => Items.Load(id);");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var error = Assert.Single(diagnostics);
        Assert.Equal("FOAM411", error.Id);
        Assert.Equal("Items.Load(id)", Text(run, error.Location));
    }

    [Fact]
    public async Task Analyze_Should_ReportOnlyTheBindingError_When_ThePlanContainsAnUnknownCall()
    {
        // arrange
        var test = Create("Item", "Items.Load(1).Then(_ => MissingFactory())");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM210", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public async Task Analyze_Should_ReportOnlyTheInputRequirement_When_TheLoadedValueIsUsedByAGuardedStep()
    {
        // arrange
        var test = Create("Item", "Items.Load(1).Then(item => Items.Write(item))");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM401", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public async Task Analyze_Should_KeepTheError_When_ProjectOptionsSuppressIt()
    {
        // arrange
        var test = Create("Item", "Items.Load(1)");
        var options = test.Compilation.Options;
        test.SetOptions(
            options.WithSpecificDiagnosticOptions(
                options.SpecificDiagnosticOptions.SetItem("FOAM411", ReportDiagnostic.Suppress)));

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM411", issue.Id);
        Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
        Assert.False(issue.IsSuppressed);
    }

    private static string Text(RunResult run, Location location)
        => run
            .Input.SyntaxTrees.Single(tree => tree.FilePath == location.GetLineSpan().Path)
            .GetText()
            .ToString(location.SourceSpan);

    private static CompilationTest Create(string type, string body, string members = "", string attribute = "")
        => new(
            Steps
                + $$"""
                [Step]
                public sealed partial record Forwarded
                {
                    [return: Requires<Authorized>]
                    private IStep<Item> Execute() => Items.Load(1);
                }

                [Step]
                public sealed partial record AlreadyChecked
                {
                    [return: Requires<Authorized>]
                    private IStep<Item> Execute() => Items.Load(1).Do(item => Items.Check(item));
                }

                [Step]
                public sealed partial record Operation(Item Other, bool Flag)
                {
                    {{attribute}}
                    private IStep<{{type}}> Execute() => {{body}};
                    {{members}}
                }
                """,
            withResilience: true);
}
