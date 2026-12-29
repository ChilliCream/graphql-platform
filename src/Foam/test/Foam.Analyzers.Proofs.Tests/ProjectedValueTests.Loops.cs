namespace Foam.Analyzers.Tests;

public sealed partial class ProjectedValueTests
{
    private const string CheckAndReadItems = "ForEach(l, i => CanRead(i).Then(_ => Read(i)))";

    [Theory]
    [InlineData("from b in LoadBox(Id) let l = b.One from r in " + CheckAndReadItems + " select r[0]")]
    [InlineData("from b in LoadBox(Id) let l = b.NewOne from r in " + CheckAndReadItems + " select r[0]")]
    [InlineData(
        "from b in LoadBox(Id) let l = b.One "
            + "from r in ParallelForEach(l, i => Pause().Then(_ => CanRead(i)).Then(_ => Read(i))) select r[0]")]
    [InlineData("from b in LoadBox(Id) from r in ForEach(b.One, i => CanRead(i).Then(_ => Read(i))) select r[0]")]
    [InlineData("LoadBox(Id).Map(b => b.One).Then(l => " + CheckAndReadItems + ").Map(r => r[0])")]
    [InlineData(
        "from b in LoadBox(Id) from r in b is { One: var l } ? " + CheckAndReadItems
            + " : ForEach(new[] { 1 }, _ => Refuse(2)) select r[0]")]
    [InlineData(
        "from b in LoadBox(Id) from r in b.Inner is { } c ? ForEach(c.One, i => CanRead(i).Then(_ => Read(i))) "
            + ": ForEach(new[] { 1 }, _ => Refuse(2)) select r[0]")]
    // One item has a name after the loop.
    [InlineData("from b in LoadBox(Id) let l = b.One let i = l[0] " + CheckThenRead)]
    // The loop returns the values that its body names.
    [InlineData(
        "from b in LoadBox(Id) from l in ForEach(new[] { b }, x => from u in Ok(1) let j = x.New select j) "
            + "let i = l[0] " + CheckThenRead)]
    [InlineData(
        "from b in LoadBox(Id) from l in ForEach(new[] { b }, x => from u in Ok(1) let j = x.New select j) "
            + "from r in " + CheckAndReadItems + " select r[0]")]
    public async Task Link_Should_FollowTheCheck_When_TheValueComesFromALoop(string plan)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var outcome = await ExecuteAsync(Caller(plan), setup);

            // assert
            Assert.Equal((setup, "read 1, ran Read", "refused, ran "), (setup, outcome.Allowed, outcome.Denied));
        }
    }

    [Theory]
    // A check inside the loop counts for the item of that round only, not for the list that the loop returns.
    [InlineData(
        "from b in LoadBox(Id) from l in ForEach(b.One, x => from u in Ok(1) where CanRead(x) select x) "
            + "let i = l[0] from r in Read(i) select r",
        "i")]
    [InlineData(
        "from b in LoadBox(Id) from l in ForEach(b.One, x => CanRead(x).Then(_ => Ok(x))) "
            + "from r in ForEach(l, i => Read(i)) select r[0]",
        "i")]
    [InlineData(
        "from b in LoadBox(Id) let l = b.One from u in ForEach(l, x => CanRead(x)) "
            + "from r in ForEach(l, i => Read(i)) select r[0]",
        "i")]
    // A check on the list says nothing about its items.
    [InlineData(
        "from b in LoadBox(Id) let l = b.One where CanReadAll(l) from r in ForEach(l, i => Read(i)) select r[0]",
        "i")]
    [InlineData(
        "from b in LoadBox(Id) let l = b.One let i = l[0] where CanRead(i) from r in Read(l[0]) select r",
        "l[0]")]
    // A conversion gives each call its own item.
    [InlineData("from b in LoadBox(Id) let l = b.Aliases from r in " + CheckAndReadItems + " select r[0]", "i")]
    // C# selects the other overload once it knows the type of the argument.
    [InlineData(
        "from b in LoadBox(Id) let l = Other.Many(b.First) from r in " + CheckAndReadItems + " select r[0]",
        "i")]
    [InlineData(
        "from b in LoadBox(Id) let n = b.First.Id let l = b.First.ScaleAll(n) from r in " + CheckAndReadItems
            + " select r[0]",
        "i")]
    [InlineData(
        "from b in LoadBox(Id) from l in ForEach(b.One, x => from u in Ok(1) let j = Other.Choose(x) select j) "
            + "let i = l[0] " + CheckThenRead,
        "i")]
    [InlineData(
        "from b in LoadBox(Id) from l in ForEach(b.One, x => from u in Ok(1) let j = Other.Choose(x) select j) "
            + "from r in " + CheckAndReadItems + " select r[0]",
        "i")]
    [InlineData(
        "from b in LoadBox(Id) let l = b.One from r in ForEach(l, x => from u in Ok(1) let i = Other.Choose(x) "
            + CheckThenRead + ") select r[0]",
        "i")]
    public void Link_Should_RequireTheCheck_When_ItDoesNotCoverTheItem(string plan, string argument)
        => AssertError(Caller(plan), "FOAM401", argument);
}
