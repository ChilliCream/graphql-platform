namespace Foam.Analyzers.Tests;

public sealed partial class ProjectedValueTests
{
    private const string Load = "from b in LoadBox(Id) from r in ";
    private const string CheckAndRead = " ? CanRead(i).Then(_ => Read(i)) : Refuse(2) select r";
    private const string CheckAndReadArm = " => CanRead(i).Then(_ => Read(i)), _ => Refuse(2) } select r";

    [Theory]
    [InlineData(Load + "b.First is { } i" + CheckAndRead)]
    [InlineData(Load + "b.First is Item i" + CheckAndRead)]
    [InlineData(Load + "b.First is { Id: var n } i" + CheckAndRead)]
    [InlineData(Load + "b.First is not null and var i" + CheckAndRead)]
    [InlineData(Load + "b.Maybe is { } i" + CheckAndRead)]
    [InlineData(Load + "b.Any is Item i" + CheckAndRead)]
    [InlineData(Load + "b is { First: var i }" + CheckAndRead)]
    [InlineData(Load + "b.Inner is { First: { } i }" + CheckAndRead)]
    [InlineData(Load + "b.Pair is { Left: var i }" + CheckAndRead)]
    [InlineData(Load + "b is (var i, _)" + CheckAndRead)]
    [InlineData(Load + "b is var (i, _)" + CheckAndRead)]
    [InlineData(Load + "b.One is [var i, ..]" + CheckAndRead)]
    [InlineData(Load + "b.First is { } f && f with { Id = Id } is { } i" + CheckAndRead)]
    [InlineData(Load + "b.First is not { } i ? Refuse(2) : CanRead(i).Then(_ => Read(i)) select r")]
    [InlineData(Load + "(Id < 9 ? b.First : b.Second) is { } i" + CheckAndRead)]
    // The index of an array does not depend on the interface of a step in it.
    [InlineData(Load + "b.Loads[0].Item is { } i" + CheckAndRead)]
    [InlineData("LoadBox(Id).Then(b => b.First is { } i ? CanRead(i).Then(_ => Read(i)) : Refuse(2))")]
    [InlineData(
        "from b in LoadBox(Id) where b.First is { } i ? CanRead(i).Then(_ => Read(i)).Then(_ => Ok()) "
            + ": Refuse(2).Then(_ => Ok()) select \"read 1\"")]
    [InlineData(Load + "b.First switch { { } i" + CheckAndReadArm)]
    [InlineData(Load + "b.First switch { Item i" + CheckAndReadArm)]
    [InlineData(Load + "b switch { { First: var i }" + CheckAndReadArm)]
    [InlineData(Load + "b switch { { First: var f } when f.Id < 9 && f is { } i" + CheckAndReadArm)]
    // Both names are the same item.
    [InlineData(Load + "b.First switch { { } i and var j => CanRead(i).Then(_ => Read(j)), _ => Refuse(2) } select r")]
    // The member makes a new item each time, so a second read would pass on an unchecked one.
    [InlineData(Load + "b.New is { } i" + CheckAndRead)]
    [InlineData(Load + "b.Create() is { } i" + CheckAndRead)]
    [InlineData(Load + "b is { New: var i }" + CheckAndRead)]
    [InlineData(Load + "b.NewOne is [var i]" + CheckAndRead)]
    [InlineData(Load + "b.New switch { { Id: > 90 } => Refuse(2), { } i when i.Id < 90" + CheckAndReadArm)]
    [InlineData(Load + "b switch { { New: var i }" + CheckAndReadArm)]
    // A value computed from a pattern variable counts once it has a name.
    [InlineData(
        Load + "b.Inner is { } c ? (from u in Ok(1) let i = c.First where CanRead(i) from s in Read(i) select s) "
            + ": Refuse(2) select r")]
    [InlineData(
        Load + "b.Inner is { } c ? (from u in Ok(1) let i = c.New where CanRead(i) from s in Read(i) select s) "
            + ": Refuse(2) select r")]
    [InlineData(
        Load + "b.First is { } f ? (from u in Ok(1) let i = f with { Id = Id } where CanRead(i) "
            + "from s in Read(i) select s) : Refuse(2) select r")]
    [InlineData(Load + "b.First is { } f ? Ok(Other.Only(f))" + ThenCheckThenRead + " : Refuse(2) select r")]
    [InlineData(
        Load + "b.First is { Id: var n } ? Ok(Other.Choose(n))" + ThenCheckThenRead + " : Refuse(2) select r")]
    public async Task Link_Should_FollowTheCheck_When_APatternNamesTheValue(string plan)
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
    // The check covers another value.
    [InlineData(
        Load + "b is { First: var i, Second: var j } ? CanRead(i).Then(_ => Read(j)) : Refuse(2) select r",
        "j")]
    [InlineData(
        Load + "b.First is { } i && b.First is { } j ? CanRead(i).Then(_ => Read(j)) : Refuse(2) select r",
        "j")]
    [InlineData(Load + "b.First is { } i ? CanRead(i).Then(_ => Read(b.First)) : Refuse(2) select r", "b.First")]
    [InlineData(
        Load + "b.First is { } i ? CanRead(i).Then(_ => Ok(i with { Id = 5 })).Then(j => Read(j)) : Refuse(2) select r",
        "j")]
    // A conversion gives each call its own value.
    [InlineData(Load + "b.Alias is { } i" + CheckAndRead, "i")]
    [InlineData(Load + "b is { Alias: var i }" + CheckAndRead, "i")]
    [InlineData(Load + "b.Alias switch { { } i" + CheckAndReadArm, "i")]
    [InlineData(Load + "b.First.Id is { } i ? CanReadAny(i).Then(_ => ReadAny(i)) : Refuse(2) select r", "i")]
    [InlineData(Load + "b.Number is { } i ? CanNumber(i).Then(_ => ReadNumber(i)) : Refuse(2) select r", "i")]
    [InlineData(
        "from b in LoadBox(Id) let n = b.Number "
            + "from r in n is { } i ? CanNumber(i).Then(_ => ReadNumber(i)) : Refuse(2) select r",
        "i")]
    [InlineData(
        Load + "b.Number switch { var j and { } i => CanNumber(j).Then(_ => ReadNumber(i)), _ => Refuse(2) } select r",
        "i")]
    // C# selects the extension method and the other overload only when it knows the type of the argument.
    [InlineData(Load + "Other.Choose(b.First) is { } i" + CheckAndRead, "i")]
    [InlineData(
        Load + "b.First is { } f ? Ok(Other.Choose(f))" + ThenCheckThenRead + " : Refuse(2) select r",
        "i")]
    [InlineData(Load + "b.First is { } f && Other.Choose(f) is { } i" + CheckAndRead, "i")]
    [InlineData(
        Load + "b.First is { Id: var n } ? Ok(Other.Scale(n))" + ThenCheckThenRead + " : Refuse(2) select r",
        "i")]
    [InlineData("from b in LoadBox(Id) let n = b.First.Id from r in b.First.Scale(n) is { } i" + CheckAndRead, "i")]
    [InlineData(Load + "b.First.Take(b.Loader) is { } i" + CheckAndRead, "i")]
    [InlineData(Load + "b.First.Load<Boxes.S.LoadBox>(1) is { } i" + CheckAndRead, "i")]
    // C# selects another extension member once the step has its interface.
    [InlineData("Shared.Loader is (var i, _) ? CanRead(i).Then(_ => Read(i)) : Refuse(2)", "i")]
    [InlineData("Shared.Loader is var (i, _) ? CanRead(i).Then(_ => Read(i)) : Refuse(2)", "i")]
    [InlineData("Shared.Loader is { Note: var i } ? CanRead(i).Then(_ => Read(i)) : Refuse(2)", "i")]
    [InlineData("Shared.Loader is [var i] ? CanRead(i).Then(_ => Read(i)) : Refuse(2)", "i")]
    [InlineData(Load + "b is { Loader: (var i, _) }" + CheckAndRead, "i")]
    [InlineData(Load + "b is { Loader: { Note: var i } }" + CheckAndRead, "i")]
    [InlineData(
        Load + "b.Loader is var s ? Ok(s.Peek(Other))" + ThenCheckThenRead + " : Refuse(2) select r",
        "i")]
    [InlineData(Load + "b.Loader[0] is { } i" + CheckAndRead, "i")]
    [InlineData(Load + "b.Loader[^1] is { } i" + CheckAndRead, "i")]
    [InlineData(Load + "b.Loader is var s && s[0] is { } i" + CheckAndRead, "i")]
    [InlineData("from b in LoadBox(Id) let i = b.Loader[0] " + CheckThenRead, "i")]
    [InlineData(Load + "Boxes.S.LoadBox.Fetch(b.First) is { } i" + CheckAndRead, "i")]
    [InlineData(
        Load + "b.Any is (Boxes.S.LoadBoxClass or IStep<Box>) and var s && Other.Take(s) is { } i" + CheckAndRead,
        "i")]
    public void Link_Should_RequireTheCheck_When_APatternNamesAnotherValue(string plan, string argument)
        => AssertError(Caller(plan), "FOAM401", argument);

    [Theory]
    // The variable gives its guessed type to another value. A referenced step has its interface, so its type is certain.
    [InlineData("from b in LoadBox(Id) let i = b.Loader is (var a, _) ? a : Other " + CheckThenRead)]
    [InlineData(
        "Shared.Loader is (var a, _) ? (from b in LoadBox(Id) let i = (Id < 9 ? a : b.First) where CanRead(i) "
            + "from s in Read(i) select s) : Refuse(2)")]
    public void Link_Should_RequireTheCheck_When_TheVariableOfAPatternIsAGuess(string plan)
    {
        // act
        var result = CreateTest(Caller(plan) + Control, Setup.SameProject).Run();

        // assert
        Assert.Equal("FOAM401 i", Describe(result));
    }

    [Theory]
    // A test does not give the member a name, so each use reads it again.
    [InlineData(
        "b.First is not null ? CanRead(b.First).Then(_ => Read(b.First)) : Refuse(2)",
        "FOAM401 b.First, FOAM404 b.First")]
    [InlineData(
        "b.Inner is { } c ? CanRead(c.First).Then(_ => Read(c.First)) : Refuse(2)",
        "FOAM401 c.First, FOAM404 c.First")]
    [InlineData(
        "b.First is { } i ? CanRead(i).Then(_ => Ok(i = Other)).Then(_ => Read(i)) : Refuse(2)",
        "FOAM201 i = Other, FOAM401 i")]
    [InlineData(
        "b.Counter is var i ? CanCount(i).Then(_ => Ok(i.Count = 5)).Then(_ => ReadCount(i)) : Refuse(2)",
        "FOAM201 i.Count = 5, FOAM401 i")]
    public void Link_Should_RequireTheCheck_When_ThePatternValueIsReadAgainOrWritten(string body, string expected)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var result = CreateTest(Caller($"LoadBox(Id).Then(b => {body})") + Control, setup).Run();

            // assert
            Assert.Equal((setup, expected), (setup, Describe(result)));
        }
    }
}
