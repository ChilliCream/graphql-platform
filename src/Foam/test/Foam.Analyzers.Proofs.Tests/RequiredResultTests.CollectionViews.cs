namespace Foam.Analyzers.Tests;

public sealed partial class RequiredResultTests
{
    private const string ListView = "System.Collections.Generic.IReadOnlyList<Item>";
    private const string ListClass = "System.Collections.Generic.List<Item>";
    private const string EnumerableView = "System.Collections.Generic.IEnumerable<Item>";
    private const string Loop = "ForEach(l, item => Items.Check(item))";

    public static TheoryData<string, string, bool> CollectionViews()
    {
        var rows = new TheoryData<string, string, bool>();
        foreach (
            var (body, members) in new (string Body, string Members)[]
            {
                ("from all in {0} let l = (" + ListView + ")all from _ in " + Loop + " select all", ""),
                ("{0}.Do(all => CheckAll(all))", "private IStep<Unit> CheckAll(" + ListView + " l) => " + Loop + ";"),
                (
                    "{0}.Do(all => CheckAll(all))",
                    "private IStep<Unit> CheckAll(" + EnumerableView + " l) => " + Loop + ";"),
                ("{0}.Do(all => CheckAll(all))", "private IStep<Unit> CheckAll(" + ListClass + " l) => " + Loop + ";"),
                ("{0}.Do(all => Ok<" + ListView + ">(all).Then(l => " + Loop + "))", ""),
                ("{0}.Do(all => Ok(all).Map(value => (" + ListView + ")value).Then(l => " + Loop + "))", ""),
                ("{0}.Do(all => all is " + ListView + " l ? Ok(" + Loop + ") : Error(new Denied()))", ""),
                ("new ViewOf<" + ListView + ">({0}.Map(all => (" + ListView + ")all)).Do(l => " + Loop + ")", ""),
                ("WhenAll({0}, new Plain(1)).Then((all, _) => Ok<" + ListView + ">(all).Then(l => " + Loop + "))", "")
            })
        {
            rows.Add(body, members, true);
            rows.Add(body, members, false);
        }
        return rows;
    }

    [Theory]
    [MemberData(nameof(CollectionViews))]
    public async Task Analyze_Should_UseTheLookupType_When_ACollectionIsViewedThroughAnotherType(
        string body,
        string members,
        bool page)
    {
        // arrange
        var lookup = page ? "new PageLookup()" : "new ListLookup()";
        var expression = string.Format(System.Globalization.CultureInfo.InvariantCulture, body, lookup);
        var test = CreateViewCase("Item", "Ok(" + expression + ").Map(_ => Other)", members);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(page ? ["FOAM411"] : [], issues.Select(static issue => issue.Id));
        if (!page)
        {
            run.AssertValid();
        }
    }

    [Theory]
    [InlineData("new ForwardPage()", true)]
    [InlineData("new ForwardList()", false)]
    [InlineData("new ArrayLookup()", false)]
    [InlineData("new InterfaceLookup()", false)]
    [InlineData("new ObjectLookup()", true)]
    public async Task Analyze_Should_UseTheDeclaredResult_When_AForwardedOrOpaqueLookupHasACollectionView(
        string lookup,
        bool uncheckedResult)
    {
        // arrange
        var body = lookup + ".Map(all => (" + ListView + ")all).Then(l => " + Loop + ").Map(_ => Other)";
        var test = CreateViewCase("Item", body);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(uncheckedResult ? ["FOAM411"] : [], issues.Select(static issue => issue.Id));
        if (!uncheckedResult)
        {
            run.AssertValid();
        }
    }

    [Theory]
    [InlineData("new NestedPageLookup()", true)]
    [InlineData("new NestedListLookup()", false)]
    public async Task Analyze_Should_UseTheDeclaredElementType_When_AnInnerCollectionHasACollectionView(
        string lookup,
        bool uncheckedResult)
    {
        // arrange
        var body =
            lookup
            + ".Then(outer => ForEach(outer, inner => Ok<"
            + ListView
            + ">(inner).Then(l => "
            + Loop
            + "))).Map(_ => Other)";
        var test = CreateViewCase("Item", body);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(uncheckedResult ? ["FOAM411"] : [], issues.Select(static issue => issue.Id));
        if (!uncheckedResult)
        {
            run.AssertValid();
        }
    }

    [Theory]
    [InlineData("new PageLookup()", true)]
    [InlineData("new ListLookup()", false)]
    public async Task Analyze_Should_KeepEachLookupType_When_DifferentCollectionsJoinAsOneInterface(
        string lookup,
        bool uncheckedResult)
    {
        // arrange
        var body =
            "(Flag ? Ok("
            + lookup
            + ".Map(all => ("
            + ListView
            + ")all))"
            + " : Ok(new ListLookup().Map(all => ("
            + ListView
            + ")all)))"
            + ".Then(l => "
            + Loop
            + ").Map(_ => Other)";
        var test = CreateViewCase("Item", body);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(uncheckedResult ? ["FOAM411"] : [], issues.Select(static issue => issue.Id));
        if (!uncheckedResult)
        {
            run.AssertValid();
        }
    }

    [Theory]
    [InlineData("new PageLookup()", true)]
    [InlineData("new ListWithPageLookup()", false)]
    public async Task Analyze_Should_NotUseTheViewType_When_ADeclaredListIsDowncast(string lookup, bool uncheckedResult)
    {
        // arrange
        var test = CreateViewCase(
            "Item",
            lookup + ".Map(all => (Page<Item>)all).Then(l => " + Loop + ").Map(_ => Other)");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(uncheckedResult ? ["FOAM411"] : [], issues.Select(static issue => issue.Id));
        if (!uncheckedResult)
        {
            run.AssertValid();
        }
    }

    private static CompilationTest CreateViewCase(string type, string body, string members = "")
    {
        var test = CreateReviewCase(type, body, members);
        test.Add(
            """
            using System.Collections.Generic;
            using Foam;
            namespace Example;

            public sealed class Page<T> : List<T>
            {
                public required T Extra { get; init; }
            }

            [Step]
            public sealed partial record PageLookup
            {
                [return: Requires<Authorized>]
                private Page<Item> Execute() => new() { Extra = new Item(1) };
            }

            [Step]
            public sealed partial record ListLookup
            {
                [return: Requires<Authorized>]
                private List<Item> Execute() => [new Item(1)];
            }

            [Step]
            public sealed partial record ListWithPageLookup
            {
                [return: Requires<Authorized>]
                private List<Item> Execute() => new Page<Item> { Extra = new Item(1) };
            }

            [Step]
            public sealed partial record ForwardPage
            {
                [return: Requires<Authorized>]
                private IStep<Page<Item>> Execute() => new PageLookup();
            }

            [Step]
            public sealed partial record ForwardList
            {
                [return: Requires<Authorized>]
                private IStep<List<Item>> Execute() => new ListLookup();
            }

            [Step]
            public sealed partial record ArrayLookup
            {
                [return: Requires<Authorized>]
                private Item[] Execute() => [new Item(1)];
            }

            [Step]
            public sealed partial record InterfaceLookup
            {
                [return: Requires<Authorized>]
                private IReadOnlyList<Item> Execute() => new Page<Item> { Extra = new Item(1) };
            }

            [Step]
            public sealed partial record ObjectLookup
            {
                [return: Requires<Authorized>]
                private object Execute() => new List<Item> { new Item(1) };
            }

            [Step]
            public sealed partial record NestedPageLookup
            {
                [return: Requires<Authorized>]
                private List<Page<Item>> Execute() => [new() { Extra = new Item(1) }];
            }

            [Step]
            public sealed partial record NestedListLookup
            {
                [return: Requires<Authorized>]
                private List<List<Item>> Execute() => [[new Item(1)]];
            }

            [Step]
            public sealed partial record ViewOf<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Next;
            }
            """,
            "LookupViews.cs");
        return test;
    }
}
