namespace Foam.Analyzers.Tests;

public sealed partial class RequiredResultTests
{
    [Theory]
    [InlineData("Items.Check(new Item(1))")]
    [InlineData("Items.Check(Other)")]
    public async Task Analyze_Should_KeepTheResultError_When_ARecursiveContinuationCannotRun(string check)
    {
        // arrange
        var test = CreateReviewCase("Item", "new Open(0, Other)");
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Example;

            [Step]
            public sealed partial record Serve(int N, Item Other)
            {
                private IStep<Unit> Execute() => new Open(N, Other).Then(_ => new Serve(N + 1, Other));
            }

            [Step]
            public sealed partial record Open(int N, Item Other)
            {
                private IStep<Item> Execute()
                    => N > 9 ? Ok(new Serve(0, Other).Then(_ => {{check}}).Then(_ => new Plain(1))) : Ok(Items.Load(1));
            }
            """,
            "Open.cs");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM411", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public async Task Analyze_Should_KeepTheResultError_When_AnUnreachableRecoveryHasAnUnnamedCheck()
    {
        // arrange
        var test = CreateReviewCase("Item", "Items.Load(1).Do(_ => Ok().OrElse(_ => Items.Check(new Item(1))))");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM411", "FOAM309", "FOAM404"], diagnostics.Select(static error => error.Id));
    }

    [Theory]
    [InlineData("new ListItems().Do(all => ForEach(all, x => Items.Check(x)))", null)]
    [InlineData("new ListItems().Do(all => new AllowList(all))", null)]
    [InlineData("new ListItems().Do(all => ForEach(all, x => Flag ? Ok(Items.Check(x)) : Error(new Denied())))", null)]
    [InlineData(
        "new ListItems().Do(all => ForEach(all, x => Check(x)))",
        null,
        "private IStep<Unit> Check(Item item) => Items.Check(item);")]
    [InlineData(
        "new ListItems().Do(all => ForEach(System.Linq.Enumerable.Take(all, 1), x => Items.Check(x)))",
        "FOAM411")]
    [InlineData(
        "new ListItems().Do(all => ForEach(System.Linq.Enumerable.Where(all, x => x.Id > 0), x => Items.Check(x)))",
        "FOAM411")]
    [InlineData(
        "new ListItems().Do(all => ForEach(System.Linq.Enumerable.ToList(all), x => Items.Check(x)))",
        "FOAM411")]
    [InlineData("new ListItems().Do(all => ForEach(all, x => Flag ? Ok(Items.Check(x)) : Ok()))", "FOAM411")]
    [InlineData("new ListItems().Do(all => When(Flag, ForEach(all, x => Items.Check(x))))", "FOAM411")]
    [InlineData("new ListItems().Do(all => ForEach(all, x => Items.Check(x).OrElse(_ => Ok())))", "FOAM411")]
    [InlineData("new ListItems().Do(all => ForEach(all, x => Items.Check(x)).OrElse(_ => Ok()))", "FOAM411")]
    [InlineData(
        "new ListItems().Then(all => ForEach(all, item => Allowed(item) ? Ok<Item?>(item) : Ok<Item?>(null)))"
            + ".Map(_ => Other)",
        "FOAM411",
        "private static bool Allowed([Proves<Authorized>] Item item) => item.Id > 0;",
        "Item")]
    [InlineData("new ArrayItems().Do(all => ForEach(all, x => Items.Check(x))).Map(_ => Other)", null, "", "Item")]
    [InlineData("new InterfaceItems().Do(all => ForEach(all, x => Items.Check(x))).Map(_ => Other)", null, "", "Item")]
    [InlineData("new PageItems().Do(all => ForEach(all, x => Items.Check(x))).Map(_ => Other)", "FOAM411", "", "Item")]
    [InlineData("new PageItems().Do(all => new AllowPage(all)).Map(_ => Other)", null, "", "Item")]
    [InlineData(
        "new CustomListItems().Do(all => ForEach(all, x => Items.Check(x))).Map(_ => Other)",
        "FOAM411",
        "",
        "Item")]
    [InlineData(
        "Items.Load(1).Do(i => ForEach(Ids(), _ => Ok(i)).Then(list => new AllowList(list)))",
        "FOAM411",
        "",
        "Item")]
    [InlineData(Loads + ".Do(all => new AllowList(all))", null)]
    [InlineData(
        "from all in "
            + Loads
            + " let part = ImmutableArray.CreateRange(System.Linq.Enumerable.Take(all, 1))"
            + " where new AllowList(part) select all",
        "FOAM411")]
    [InlineData(
        Loads + ".Do(all => new AllowList(all)).Then(all => ForEach(all, x => Items.Write(x)))",
        "FOAM401",
        "",
        "ImmutableArray<Item>")]
    [InlineData(
        "new RequiredPair().Do((a, b) => Items.Check(a).Then(_ => Items.Check(b))).Map(_ => Other)",
        "FOAM411",
        "",
        "Item")]
    public async Task Analyze_Should_SettleCollectionChecksOnly_When_TheProofCoversTheWholeCollection(
        string body,
        string? expected,
        string members = "",
        string type = "ImmutableArray<Item>")
    {
        // arrange
        var test = CreateCollectionCase(type, body, members);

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
    [InlineData("Part()" + CheckPair, "private IStep<(Item A, Item B)> Part() => " + Pair + ";", null)]
    [InlineData(
        "Part().Then((a, b) => Items.Check(a).Map(_ => b))",
        "private IStep<(Item A, Item B)> Part() => " + Pair + ";",
        "FOAM411")]
    [InlineData(
        Pair + ".Then(pair => CheckBoth(pair)).Map(_ => Other)",
        "private IStep<Unit> CheckBoth((Item A, Item B) pair) => Ok(pair)"
            + ".Then((a, b) => Items.Check(a).Then(_ => Items.Check(b)));",
        null)]
    [InlineData(
        Pair + ".Then(pair => CheckBoth(pair)).Map(_ => Other)",
        "private IStep<Unit> CheckBoth((Item A, Item B) pair) => Ok(pair).Then((a, b) => Items.Check(a));",
        "FOAM411")]
    [InlineData(
        "Part().Then((pair, c) => Ok(pair)" + CheckPair + ".Then(_ => Items.Check(c)).Map(_ => c))",
        "private IStep<((Item A, Item B) Pair, Item C)> Part() => WhenAll(" + Pair + ", Items.Load(3));",
        null)]
    [InlineData(
        "Part().Then((pair, c) => Ok(pair).Then((a, b) => Items.Check(a))" + ".Then(_ => Items.Check(c)).Map(_ => c))",
        "private IStep<((Item A, Item B) Pair, Item C)> Part() => WhenAll(" + Pair + ", Items.Load(3));",
        "FOAM411")]
    [InlineData(
        "WhenAll(" + Pair + ", Items.Load(3)).Then(tuple => CheckAll(tuple)).Map(_ => Other)",
        "private IStep<Unit> CheckAll(((Item A, Item B) Pair, Item C) tuple) => Ok(tuple)"
            + ".Then((pair, c) => Ok(pair)"
            + CheckPair
            + ".Then(_ => Items.Check(c)));",
        null)]
    [InlineData(
        "WhenAll(" + Pair + ", Items.Load(3)).Then(tuple => CheckAll(tuple)).Map(_ => Other)",
        "private IStep<Unit> CheckAll(((Item A, Item B) Pair, Item C) tuple) => Ok(tuple)"
            + ".Then((pair, c) => Ok(pair)"
            + CheckPair
            + ".Map(_ => default(Unit)));",
        "FOAM411")]
    [InlineData(
        "Part().Then((all, last) => ForEach(all, x => Items.Check(x)).Then(_ => Items.Check(last)).Map(_ => last))",
        "private IStep<(ImmutableArray<Item> All, Item Last)> Part() => WhenAll(" + Loads + ", Items.Load(2));",
        null)]
    [InlineData(
        "Part().Then((all, last) => ForEach(all, _ => Items.Check(Other)).Then(_ => Items.Check(last)).Map(_ => last))",
        "private IStep<(ImmutableArray<Item> All, Item Last)> Part() => WhenAll(" + Loads + ", Items.Load(2));",
        "FOAM411")]
    [InlineData(
        "Part().Then((a, b) => Items.Write(a))",
        "private IStep<(Item A, Item B)> Part() => WhenAll(new Plain(1), new Plain(2)).Do((a, b) => Items.Check(a));",
        "FOAM401")]
    public async Task Analyze_Should_CarryOnlyResultChecks_When_PrivateTuplesHaveDifferentElementNames(
        string body,
        string members,
        string? expected)
    {
        // arrange
        var test = CreateReviewCase("Item", body, members);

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

    private static CompilationTest CreateCollectionCase(string type, string body, string members)
    {
        var test = CreateReviewCase(type, body, members);
        test.Add(
            """
            using System.Collections;
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using Foam;
            using static Foam.Flow;
            namespace Example;

            [Step]
            public sealed partial record ListItems
            {
                [return: Requires<Authorized>]
                private ImmutableArray<Item> Execute() => [new Item(1), new Item(2)];
            }

            [Step]
            public sealed partial record AllowList([Proves<Authorized>] ImmutableArray<Item> Items)
            {
                private Unit Execute() => default;
            }

            [Step]
            public sealed partial record ArrayItems
            {
                [return: Requires<Authorized>]
                private Item[] Execute() => [new Item(1)];
            }

            [Step]
            public sealed partial record InterfaceItems
            {
                [return: Requires<Authorized>]
                private IReadOnlyList<Item> Execute() => new List<Item> { new(1) };
            }

            public sealed class ItemPage : IReadOnlyList<Item>
            {
                public int Total => 1;
                public int Count => 0;
                public Item this[int index] => throw new System.ArgumentOutOfRangeException(nameof(index));
                public IEnumerator<Item> GetEnumerator() => System.Linq.Enumerable.Empty<Item>().GetEnumerator();
                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }

            [Step]
            public sealed partial record PageItems
            {
                [return: Requires<Authorized>]
                private ItemPage Execute() => new();
            }

            [Step]
            public sealed partial record AllowPage([Proves<Authorized>] ItemPage Page)
            {
                private Unit Execute() => default;
            }

            public sealed class ItemList : List<Item> { }

            [Step]
            public sealed partial record CustomListItems
            {
                [return: Requires<Authorized>]
                private ItemList Execute() => new();
            }

            [Step]
            public sealed partial record RequiredPair
            {
                [return: Requires<Authorized>]
                private (Item, Item) Execute() => (new Item(1), new Item(2));
            }
            """,
            "ListSteps.cs");
        return test;
    }
}
