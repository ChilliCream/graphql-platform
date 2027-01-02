using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class RequiredResultTests
{
    private const string ReturnRequirement = "[return: Requires<Authorized>]";
    private const string Loads = "ForEach(Ids(), id => Items.Load(id))";
    private const string CheckAll = "ForEach(all, item => Items.Check(item))";
    private const string CheckPair = ".Then((a, b) => Items.Check(a).Then(_ => Items.Check(b)).Map(_ => a))";
    private const string Pair = "WhenAll(Items.Load(1), Items.Load(2))";

    [Theory]
    [InlineData(
        "Item",
        "Items.Load(1).Do(i => ForEach(Ids(), _ => Ok(i))" + ".Then(list => ForEach(list, x => Items.Check(x))))")]
    [InlineData(
        "Item",
        "from i in Items.Load(1) from hits in ForEach(Ids(), id => new Plain(id).Map(_ => i))"
            + " where ForEach(hits, h => Items.Check(h)) select i")]
    [InlineData(
        "Unit",
        "ForEach(Ids(), n => Items.Load(n).Then(i => ForEach(Ids(), _ => Ok(i))"
            + ".Then(l => ForEach(l, x => Items.Check(x)))))")]
    [InlineData(
        "ImmutableArray<Item>",
        Loads + ".Do(l => ForEach(Ids(), _ => Ok(l)).Then(ll => ForEach(ll, k => ForEach(k, x => Items.Check(x)))))")]
    [InlineData(
        "Item",
        "Items.Load(1).Do(i => Copies(i).Then(list => ForEach(list, x => Items.Check(x))))",
        "private IStep<ImmutableArray<Item>> Copies(Item item) => ForEach(Ids(), _ => Ok(item));")]
    [InlineData(
        "Item",
        "Items.Load(1).Do(i => ParallelForEach(Ids(), _ => new Note().Map(_ => i), 2)"
            + ".Then(list => ParallelForEach(list, x => new AllowLater(x), 2)))")]
    [InlineData(
        "Item",
        "Items.Load(1).Do(i => ForEach(Ids(), _ => Ok(i)).Then(list => ForEach(list, x =>"
            + " IsAllowed(x) ? Ok() : Error(new Denied()))))",
        "private static bool IsAllowed([Proves<Authorized>] Item item) => item.Id > 0;")]
    public async Task Analyze_Should_KeepEntryCheck_When_ASecondLoopChecksCopies(
        string type,
        string body,
        string members = "")
    {
        // arrange
        var test = CreateReviewCase(type, body, members);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM411", Assert.Single(diagnostics).Id);
    }

    [Theory]
    [InlineData("Unit", Loads + ".Then(list => ForEach(list, x => Items.Check(x)))")]
    [InlineData(
        "Item",
        "from i in new Plain(1) from hits in " + Loads + " where ForEach(hits, h => Items.Check(h)) select i")]
    [InlineData("Unit", "ForEach(Ids(), n => " + Loads + ".Then(l => ForEach(l, x => Items.Check(x))))")]
    [InlineData(
        "Unit",
        "ForEach(Ids(), n => " + Loads + ").Then(ll => ForEach(ll, l => ForEach(l, x => Items.Check(x))))")]
    [InlineData(
        "Unit",
        "LoadAll().Then(l => ForEach(l, x => Items.Check(x)))",
        "private IStep<ImmutableArray<Item>> LoadAll() => " + Loads + ";")]
    [InlineData(
        "Unit",
        "ParallelForEach(Ids(), id => new LoadLater(id), 2)"
            + ".Then(list => ParallelForEach(list, x => new AllowLater(x), 2))")]
    [InlineData(
        "Unit",
        Loads + ".Then(list => ForEach(list, x => IsAllowed(x) ? Ok() : Error(new Denied())))",
        "private static bool IsAllowed([Proves<Authorized>] Item item) => item.Id > 0;")]
    public async Task Analyze_Should_DropLoopCheck_When_TheCheckedValuesWereLoadedInTheLoop(
        string type,
        string body,
        string members = "")
    {
        // arrange
        var test = CreateReviewCase(type, body, members);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(diagnostics);
        run.AssertValid();
    }

    [Theory]
    [InlineData("Item", "from a in Items.Load(1) from b in Items.Load(2) select b", "Items.Load(1)")]
    [InlineData("Item", "Items.Load(1).Map(_ => Other)", "Items.Load(1)")]
    [InlineData("(Item, int)", "from i in Items.Load(1) select (new Item(i.Id), i.Id)", "Items.Load(1)")]
    [InlineData("Item", "Items.Load(1).Then(i => Flag ? Ok(i) : Ok(Other))", "Items.Load(1)")]
    [InlineData(
        "Item",
        "Flag ? Ok(new Operation(Other, false).Then(_ => Items.Load(2))) : Ok(Items.Load(1))",
        "new Operation(Other, false)")]
    public async Task Analyze_Should_RejectForwarding_When_TheReturnValueDoesNotNameTheLoad(
        string type,
        string body,
        string call)
    {
        // arrange
        var test = CreateReviewCase(type, body, attribute: ReturnRequirement);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM411", issue.Id);
        Assert.Equal(call, Text(run, issue.Location));
        Assert.DoesNotContain("To leave the check to the caller", issue.GetMessage(), StringComparison.Ordinal);
        Assert.Contains(
            "'[return: Requires<Authorized>]' on 'Execute' of 'Operation' covers only the value that it returns.",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ImmutableArray<Item>", Loads)]
    [InlineData("(Item, Item)", Pair)]
    [InlineData("(Item, int)", "from i in Items.Load(1) select (i, i.Id)")]
    [InlineData("Item", "from a in Items.Load(1) where Items.Check(a) from b in Items.Load(2) select b")]
    [InlineData("Item", "Flag ? Ok(new Operation(Other, false)) : Ok(Items.Load(1))")]
    public async Task Analyze_Should_AllowForwarding_When_TheReturnValueNamesTheLoad(string type, string body)
    {
        // arrange
        var test = CreateReviewCase(type, body, attribute: ReturnRequirement);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(diagnostics);
        run.AssertValid();
    }

    [Theory]
    [InlineData("ForEach(all, x => Items.Check(x))", null)]
    [InlineData("ForEach(all, _ => Items.Check(Other))", "FOAM411")]
    [InlineData("new AllowList(all)", null)]
    public async Task Analyze_Should_RequireCompleteCheck_When_TheListHasAReturnRequirement(
        string check,
        string? expected)
    {
        // arrange
        var test = CreateReviewCase("ImmutableArray<Item>", "new ListItems().Do(all => " + check + ")");
        test.Add(
            """
            using System.Collections.Immutable;
            using Foam;
            using static Foam.Flow;
            namespace Example;

            [Step]
            public sealed partial record ListItems
            {
                [return: Requires<Authorized>]
                private IStep<ImmutableArray<Item>> Execute() => ForEach(new[] { 1, 2 }, id => Items.Load(id));
            }

            [Step]
            public sealed partial record AllowList([Proves<Authorized>] ImmutableArray<Item> Items)
            {
                private Unit Execute() => default;
            }
            """,
            "ListSteps.cs");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal(expected is null ? [] : new[] { expected }, diagnostics.Select(static issue => issue.Id));
        if (expected is null)
        {
            run.AssertValid();
        }
    }

    [Theory]
    [InlineData("Item", "Items.Load(1)", true)]
    [InlineData("Item", "Flag ? Ok(Items.Load(1)) : Ok(Other)", true)]
    [InlineData("Item", "Items.Load(1).Then(i => Flag ? Ok(i) : Ok(Other))", false)]
    [InlineData("int", "from i in Items.Load(1) select i.Id", false)]
    [InlineData("Unit", "Items.Load(1).Map(_ => default(Unit))", false)]
    public async Task Analyze_Should_SuggestForwardingOnly_When_ItWouldFixTheError(
        string type,
        string body,
        bool suggestsForwarding)
    {
        // arrange
        var test = Create(type, body);

        // act
        var error = Assert.Single(await test.Run().AnalyzeAsync());

        // assert
        Assert.Equal("FOAM411", error.Id);
        Assert.Equal(
            suggestsForwarding,
            error
                .GetMessage()
                .Contains(
                    "To leave the check to the caller, write '[return: Requires<Authorized>]' on 'Execute' of 'Operation'.",
                    StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Items.Load(1).Then(_ => Next)", "FOAM411")]
    [InlineData("Items.Load(1).Do(item => Items.Check(item)).Then(_ => Next)", null)]
    public async Task Analyze_Should_RequireCheckOfOwnLoad_When_AWrapperForwardsTheChild(string body, string? expected)
    {
        // arrange
        var test = new CompilationTest(
            Steps
                + $$"""
                [Step]
                public sealed partial record Wrapper(IStep<Item> Next)
                {
                    [return: Requires<Authorized>]
                    private IStep<Item> Execute() => {{body}};
                }
                """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(expected is null ? [] : new[] { expected }, diagnostics.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData(
        Loads + ".Then(all => WhenAll(" + CheckAll + ", Items.Load(0).Map(_ => 1)).Map((_, _) => all))",
        "FOAM411")]
    [InlineData(Loads + ".Then(all => WhenAll(" + CheckAll + ", new Fallible(1)).Map((_, _) => all))", null)]
    [InlineData(Loads + ".Then(all => Validate(" + CheckAll + ", new Fallible(1)).Map((_, _) => all))", null)]
    [InlineData(
        Loads
            + ".Then(all => Validate(ForEach(all, x => Items.Check(Other)), new Fallible(1))"
            + ".Map((_, _) => all))",
        "FOAM411")]
    [InlineData(Loads + ".Then(all => new Fallible(1).Finally(ForEach(all, x => new Allow(x))).Map(_ => all))", null)]
    [InlineData(
        Loads + ".Then(all => new Fallible(1).Finally(ForEach(all, x => new Allow(Other))).Map(_ => all))",
        "FOAM411")]
    [InlineData(Loads + ".Then(all => Using(Ok(Other), _ => Ok(all), _ => ForEach(all, x => new Allow(x))))", null)]
    [InlineData(
        Loads + ".Then(all => Using(Ok(Other), _ => Ok(all), _ => ForEach(Ids(), x => new Allow(Other))))",
        "FOAM411")]
    public async Task Analyze_Should_CarryElementChecksOut_When_AllElementsAreChecked(string body, string? expected)
    {
        // arrange
        var test = CreateReviewCase("ImmutableArray<Item>", body);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal(expected is null ? [] : new[] { expected }, diagnostics.Select(static issue => issue.Id));
        if (expected is null)
        {
            run.AssertValid();
        }
    }

    [Theory]
    [InlineData("Part()" + CheckPair, "private IStep<(Item, Item)> Part() => " + Pair + ";")]
    [InlineData("(Flag ? Ok(" + Pair + ") : Ok(WhenAll(Items.Load(3), Items.Load(4))))" + CheckPair)]
    [InlineData(Pair + ".OrElse(_ => Ok((Other, Other)))" + CheckPair)]
    [InlineData("new Or<(Item, Item)>(" + Pair + ", (Other, Other))" + CheckPair)]
    [InlineData(
        "Part().Then((a, b) => Items.Write(a))",
        "private IStep<(Item, Item)> Part() => WhenAll(new Plain(1), new Plain(2)).Do((a, b) => Items.Check(a));")]
    [InlineData(
        Loads + ".Then(all => CheckAll(all)).Map(_ => Other)",
        "private IStep<Unit> CheckAll(ImmutableArray<Item> all) => " + CheckAll + ";")]
    [InlineData(
        Loads + ".Then(all => CheckAll(all)).Map(_ => Other)",
        "private IStep<Unit> CheckAll(System.Collections.Generic.IReadOnlyList<Item> all) => " + CheckAll + ";")]
    public async Task Analyze_Should_KeepElementIdentity_When_APlanMovesACollectionOrTuple(
        string body,
        string members = "")
    {
        // arrange
        var test = CreateReviewCase("Item", body, members);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(diagnostics);
        run.AssertValid();
    }

    [Theory]
    [InlineData(
        "Part().Then((a, b) => Items.Check(a).Map(_ => b))",
        "private IStep<(Item, Item)> Part() => " + Pair + ";",
        "Items.Load(2)")]
    [InlineData(
        Loads + ".Then(all => CheckAll(all)).Map(_ => Other)",
        "private IStep<Unit> CheckAll(System.Collections.Generic.IReadOnlyList<Item> all)"
            + " => ForEach(all, item => Items.Check(Other));",
        "Items.Load(id)")]
    public async Task Analyze_Should_Reject_When_OnlyAnotherElementIsChecked(string body, string members, string site)
    {
        // arrange
        var test = CreateReviewCase("Item", body, members);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var error = Assert.Single(diagnostics);
        Assert.Equal("FOAM411", error.Id);
        Assert.Equal(site, Text(run, error.Location));
    }

    [Theory]
    [InlineData("Items.Load(1).Do(i => Items.Check(new Item(i.Id)))")]
    [InlineData("Items.Load(1).Do(i => Items.Check(i ?? Other))")]
    [InlineData(Loads + ".Do(all => Items.Check(all[0]))", "ImmutableArray<Item>")]
    public async Task Analyze_Should_ReportBothErrors_When_TheUnnamedInputDoesNotEstablishTheCondition(
        string body,
        string type = "Item")
    {
        // arrange
        var test = CreateReviewCase(type, body);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM411", "FOAM404"], diagnostics.Select(static issue => issue.Id));
    }

    [Fact]
    public async Task Analyze_Should_KeepTheOtherError_When_UnnamedCheckProvesADifferentCondition()
    {
        // arrange
        var test = Create("Item", "Items.LoadActive(1).Do(i => Items.Check(new Item(i.Id)))");
        var options = test.Compilation.Options;
        test.SetOptions(
            options.WithSpecificDiagnosticOptions(
                options.SpecificDiagnosticOptions.SetItem("FOAM404", ReportDiagnostic.Suppress)));

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        var unnamed = Assert.Single(diagnostics, static issue => issue.Id == "FOAM404");
        Assert.Equal(DiagnosticSeverity.Error, unnamed.Severity);
        Assert.False(unnamed.IsSuppressed);
        Assert.Equal(
            ["global::Example.Active", "global::Example.Authorized"],
            diagnostics
                .Where(static issue => issue.Id == "FOAM411")
                .Select(static issue => issue.Properties["foam.fact"])
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Analyze_Should_PointAtTheArm_When_OneCallOfAPrivateMethodIsUnchecked()
    {
        // arrange
        var test = Create(
            "Item",
            "Part().Then(i => Flag ? Ok(Items.Check(i).Map(_ => i)) : Ok(i))",
            "private IStep<Item> Part() => Items.Load(1);");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var error = Assert.Single(diagnostics);
        Assert.Equal("FOAM411", error.Id);
        Assert.Equal("Ok(i)", Text(run, Assert.Single(error.AdditionalLocations)));
    }

    [Fact]
    public async Task Analyze_Should_NameTheSourceFile_When_TheUncheckedPathEndsInAnotherFile()
    {
        // arrange
        const string sourceFile = "Parts/Operation.Parts.cs";
        var test = Create("int", "Items.Load(1).Then(item => Render(item))");
        test.Add(
            """
            using Foam;
            using static Foam.Flow;
            namespace Example;
            public sealed partial record Operation
            {
                private IStep<int> Render(Item item) => Ok(item.Id);
            }
            """,
            sourceFile);

        // act
        var run = test.Run();
        var error = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal("FOAM411", error.Id);
        var path = Assert.Single(error.AdditionalLocations);
        Assert.Equal(sourceFile, path.GetLineSpan().Path);
        Assert.Equal("Ok(item.Id)", Text(run, path));
        Assert.Equal(
            "'Items.Load(1)' requires 'Authorized' on its result before 'Operation' succeeds. "
                + "The successful path 'Ok(item.Id)' at line 6 in 'Operation.Parts.cs' does not establish it. "
                + "Pass the result to a check that proves 'Authorized'. Do not remove the condition from 'Example.Items.Load'."
                + DiagnosticMessages.Docs("FOAM411"),
            error.GetMessage());
    }

    [Theory]
    [InlineData("[return: Requires<Authorized>] private int Execute() => 1;", null)]
    [InlineData(
        "private IStep<int> Execute() => Raw();"
            + " [return: Requires<Authorized>] private Result<int> Raw() => Ok(1);",
        "Raw")]
    [InlineData("private int Execute() => Raw(); [return: Requires<Authorized>] private int Raw() => 1;", "Raw")]
    [InlineData(
        "private int Execute() => 1; } public class Plain"
            + " { [return: Requires<Authorized>] public int Execute() => 1;",
        "Execute")]
    [InlineData(
        """
            private int Execute()
            {
                [return: Requires<Authorized>] static int Local() => 1;
                return Local();
            }
            """,
        "Local")]
    [InlineData(
        """
            private int Execute() => 1;
            public System.Func<int> Home() => [return: Requires<Authorized>] () => 1;
            """,
        "lambda")]
    [InlineData("private int Execute() => 1; [return: Requires<Authorized>] public delegate int Read();", "Read")]
    [InlineData(
        "private int Execute() => 1; public int Value { [return: Requires<Authorized>] get => 1; }",
        "get_Value")]
    public async Task Analyze_Should_RequireExecutePlacement_When_ReturnRequiresIsUsed(
        string declarations,
        string? site)
    {
        // arrange
        var test = new CompilationTest(
            Steps + "[Step] public sealed partial record Operation { " + declarations + " }");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        if (site is null)
        {
            Assert.Empty(diagnostics);
        }
        else
        {
            var error = Assert.Single(diagnostics);
            Assert.Equal("FOAM405", error.Id);
            Assert.Equal(
                $"'{site}' declares 'Requires<Authorized>' on its result, but only 'Execute' of a '[Step]' "
                    + "record can ask its caller for a check. Remove the attribute. See "
                    + "https://chillicream.com/docs/foam/diagnostics/foam405 or docs/diagnostics/foam405.md "
                    + "in the Foam package.",
                error.GetMessage());
        }
    }

    private static CompilationTest CreateReviewCase(
        string type,
        string body,
        string members = "",
        string attribute = "")
    {
        var test = Create(type, body, "private static int[] Ids() => []; " + members, attribute);
        test.Add(
            """
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            namespace Example;

            [Step]
            public sealed partial record Allow([Proves<Authorized>] Item Item)
            {
                private Unit Execute() => default;
            }

            [Step]
            public sealed partial record Fallible(int Id)
            {
                private Result<int> Execute() => Id > 0 ? Ok(Id) : Error(new Missing());
            }

            [Step]
            public sealed partial record Note
            {
                private async Task<int> Execute()
                {
                    await Task.Yield();
                    return 0;
                }
            }

            [Step]
            public sealed partial record AllowLater([Proves<Authorized>] Item Item)
            {
                private async Task Execute() => await Task.Yield();
            }

            [Step]
            public sealed partial record LoadLater(int Id)
            {
                [return: Requires<Authorized>]
                private async Task<Item> Execute()
                {
                    await Task.Yield();
                    return new(Id);
                }
            }

            [Step]
            public sealed partial record Plain(int Id)
            {
                private Item Execute() => new(Id);
            }

            [Step]
            public sealed partial record Or<T>(IStep<T> Next, T Fallback)
            {
                private IStep<T> Execute() => Next.OrElse(_ => Ok(Fallback));
            }
            """,
            "ReviewSteps.cs");
        return test;
    }
}
