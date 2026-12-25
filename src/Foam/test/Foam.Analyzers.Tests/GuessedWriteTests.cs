using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A copied expression must not write a variable of the plan. Before the factories exist, C# binds a call on a step
/// value to any extension method of that name, also to one of another type. The type of that method must not decide
/// which member of a struct the expression uses.
/// </summary>
public sealed class GuessedWriteTests
{
    private const string Source = """
        using System;
        using System.Collections;
        using System.Collections.Generic;
        using System.Linq;
        using System.Runtime.CompilerServices;
        using Foam;
        using static Foam.Flow;
        using static Probe.Steps;

        namespace Probe;

        public sealed record Crate(int Size)
        {
            public int Total() => Size;
            public double Real() => Size;
            public Index End() => ^1;
            public int First() => 0;
            public Range Part() => 0..1;
            public string Key() => "a";
            public Filler Fill() => new();
            public Cell Open() => new() { X = Size };
            public Crate Next() => new(Size + 1);
            public Crate Self => this;
            public Crate Twin() => new(Size + 1);
            public (Index, int) Pair() => (^1, 0);
            public List<(Index, int)> Pairs() => [(^1, 0)];
            public Index[] Ends() => [^1];
            public int[] Numbers() => [1];
            public Spot Spot() => new() { X = Size };
            public int Fill(Span<int> items) => items[0] = 7;
            public int Log(Handler text) => 1;
            public int Take(Trio items) => 1;
            public int Apply(Func<int, int> run) => run(Size);
        }
        public readonly record struct Other(int Size, int Count);
        public static class OtherExtensions
        {
            public static double Total(this Other other) => 9;
            public static int Real(this Other other) => 9;
            public static int End(this Other other) => 1;
            public static int First(this Other other) => 1;
            public static int Part(this Other other) => 1;
            public static int Key(this Other other) => 1;
            public static int Fill(this Other other) => 1;
            public static Other Open(this Other other) => other;
            public static Other Next(this Other other) => other;
            public static Keeper Twin(this Other other) => new();
            public static (int, int) Pair(this Other other) => (1, 0);
            public static List<(int, int)> Pairs(this Other other) => [(1, 0)];
            public static int[] Ends(this Other other) => [1];
            public static double[] Numbers(this Other other) => [1.0];
            public static Other Spot(this Other other) => other;
            public static int Fill(this Other other, Trio items) => 1;
            public static int Log(this Other other, string text) => 1;
            public static int Take(this Other other, Span<int> items) => 1;
        }

        public struct Bare
        {
            public int X;
            public readonly int this[int index] => X + index;
            public readonly int Slice(int start, int length) => X;
        }
        public struct Spot
        {
            public int X;
            public void Deconstruct(out int first, out Pin? second) { first = ++X; second = null; }
        }
        public sealed class Pin { public void Deconstruct(out int first, out int second) => first = second = 1; }
        public struct Window
        {
            public int X;
            public readonly int Length => 3;
            public readonly int this[int index] => X + index;
            public int Slice(int start, int length) => ++X;
        }
        public struct Cell
        {
            public int X;
            public readonly int Read(int value) => X + value;
            public int Read(double value) => ++X;
            public int Write(int value) => ++X;
            public readonly int Write(double value) => X;
            public int Bump() => ++X;
            public void Deconstruct(out int first, out int second) => first = second = ++X;
        }
        public struct Outer { public Cell Inner; public Bare Items; }
        public sealed class Shelf
        {
            public int X;
            public int Length => 3;
            public int this[int index] => ++X;
            public int Read(double value) => ++X;
            public int Read(int value) => X;
            public int Take(int value) => value;
        }
        public sealed class Job { public Func<int, int> Run { get; set; } = i => i; }
        public sealed class Keeper
        {
            public Bag Bag { get; set; }
            public int Fill(Trio items) => 1;
        }
        public struct Bag : IEnumerable
        {
            public int Sum;
            public Bag() { }
            public Bag(int size) { }
            public void Add(Span<int> items) { items[0] = 7; Sum++; }
            public IEnumerator GetEnumerator() => throw new NotSupportedException();
            public static implicit operator Bag(Span<int> items) { items[0] = 7; return new(); }
        }
        public sealed class CopyBag : IEnumerable
        {
            public int Sum;
            public void Add(Trio items) => Sum++;
            public IEnumerator GetEnumerator() => throw new NotSupportedException();
        }
        [InterpolatedStringHandler]
        public struct Handler
        {
            public Handler(int literal, int formatted) { }
            public void AppendLiteral(string text) { }
            public void AppendFormatted(Span<int> items) => items[0] = 7;
            public void AppendFormatted(int value) { }
        }
        [InlineArray(3)]
        public struct Trio
        {
            private int _first;
            public static int operator +(Trio trio, int value) => trio[0] + value;
        }
        public sealed class Filler { public static int operator +(Span<int> items, Filler filler) => items[0] = 7; }

        public static class Writes
        {
            public static int Mark(this ref Cell cell, int value) => ++cell.X;
            public static int Mark(this Cell cell, double value) => cell.X;
            public static int Fill(Span<int> items, int value) => items[0] = 7;
            public static int Fill(Trio items, double value) => 1;
            public static int Fill(Span<int> items) => items[0] = 7;
            public static int Fill(int item) => item;
            public static int Sort(Span<int> items, string key) => items[0] = 7;
            public static int Sort(Trio items, int key) => 1;
            public static int Count(Bag bag) => bag.Sum;
            public static int Pack(Bag bag) => 1;
            public static int Pack(Span<int> items, int value) => 1;
            public static int Wrap(Bag bag, string key) => 1;
            public static int Wrap(Trio trio, int key) => 1;
            public static int Wrap(Span<int> items, bool key) => 1;
            public static int Tell(Handler text, string key) => 1;
            public static int Tell(string text, int key) => 1;
            extension(ref Bare bare) { public int Length { get { bare.X++; return 3; } } }
            extension(ref Trio trio) { public int this[string key] => ++trio[0]; }
        }

        [Step] public partial record GetCrate(int Id) { private Crate Execute() => new(Id); }
        [Step] public partial record GetBare(int Id) { private Bare Execute() => new(); }
        [Step] public partial record GetWindow(int Id) { private Window Execute() => new(); }
        [Step] public partial record GetCell(int Id) { private Cell Execute() => new(); }
        [Step] public partial record GetOuter(int Id) { private Outer Execute() => new(); }
        [Step] public partial record GetShelf(int Id) { private Shelf Execute() => new(); }
        [Step] public partial record GetTrio(int Id) { private Trio Execute() => new(); }
        [Step] public partial record GetNumber(int Id) { public int Total() => Id; private int Execute() => Id; }
        [Step] public partial record Show(object? Value) { private string Execute() => "" + Value; }
        [Step] public partial record Caller(int Id)
        {
            // A property pattern can name a member with the name of this constant.
            private const int Length = 3;
            private IStep<string> Execute() => {BODY};
        }
        """;

    [Theory]
    [InlineData("GetBare(1).Then(s => s[c.End()] > 0 ? Ok($\"y {s.X}\") : Ok($\"n {s.X}\"))", "[c.End()]")]
    [InlineData("GetBare(1).Then(s => Ok(s[c.End()]).Then(q => Ok($\"{q} {s.X}\")))", "[c.End()]")]
    [InlineData("GetBare(1).Then(s => Show(s[c.End()]).Map(q => q + s.X))", "[c.End()]")]
    [InlineData("GetBare(1).Then(s => Show(s[c.Next().End()]).Map(q => q + s.X))", "[c.Next().End()]")]
    [InlineData("GetBare(1).Then(s => Show(s[0..c.End()]).Map(q => q + s.X))", "[0..c.End()]")]
    [InlineData("GetBare(1).Then(s => Show(Math.Abs(s[c.End()])).Map(q => q + s.X))", "[c.End()]")]
    [InlineData("GetBare(1).Then(s => from x in Ok(1) let e = c.End() from q in Show(s[e]) select q + s.X)", "[e]")]
    [InlineData("Ok(new Bare()).Then(s => Show(s[c.End()]).Map(q => q + s.X))", "[c.End()]")]
    [InlineData("GetOuter(1).Then(s => Show(s.Items[c.End()]).Map(q => q + s.Items.X))", "[c.End()]")]
    [InlineData("GetWindow(1).Then(s => Show(s[c.Part()]).Map(q => q + s.X))", "s[c.Part()]")]
    [InlineData("GetCell(1).Then(s => Show(s.Read(c.Real())).Map(q => q + s.X))", "s.Read(c.Real())")]
    [InlineData("GetCell(1).Then(s => Show(s.Write(c.Total())).Map(q => q + s.X))", "s.Write(c.Total())")]
    [InlineData("GetCell(1).Then(s => Show(s.Write(c.Total() + 1)).Map(q => q + s.X))", "s.Write(c.Total() + 1)")]
    [InlineData(
        "GetOuter(1).Then(s => Show(s.Inner.Write(c.Total())).Map(q => q + s.Inner.X))",
        "s.Inner.Write(c.Total())")]
    [InlineData("GetCell(1).Then(s => Show(s.Mark(c.Total())).Map(q => q + s.X))", "s.Mark(c.Total())")]
    [InlineData("from s in Ok(new Cell()) from q in Show(s.Write(c.Total())) select q + s.X", "s.Write(c.Total())")]
    [InlineData("from x in Ok(1) let s = c.Open() from q in Show(s.Bump()) select q + s.X", "s.Bump()")]
    [InlineData(
        "GetCell(1).Then(s => Show(new[] { 1 }.Sum(i => s.Write(c.Total() + i))).Map(q => q + s.X))",
        "s.Write(c.Total() + i)")]
    [InlineData(
        "GetCell(1).Then(s => Ok(1).Map(x => { var t = c.Total(); return s.Write(t); }).Map(q => $\"{q} {s.X}\"))",
        "s.Write(t)")]
    [InlineData(
        "GetCell(1).Then(s => GetCrate(2).Map(d => { var t = d.Total(); return s.Write(t); }).Map(q => $\"{q} {s.X}\"))",
        "s.Write(t)")]
    [InlineData(
        "(c.Open() is var s ? Show(1) : Show(2)).Then(x => GetCrate(2)).Then(d => Show(s.Write(d.Total()))).Map(q => q + s.X)",
        "s.Write(d.Total())")]
    [InlineData("from x in Ok(1) let s = c.Open() from q in Show(s is (1, 2) ? 1 : 0) select q + s.X", "(1, 2)")]
    [InlineData("GetTrio(1).Then(s => Show(s[c.Key()]).Map(q => q + s[0]))", "s[c.Key()]")]
    [InlineData("GetTrio(1).Then(s => Show(Writes.Fill(s[c.Part()])).Map(q => q + s[0]))", "[c.Part()]")]
    [InlineData("GetTrio(1).Then(s => Show(Writes.Sort(s, c.Key())).Map(q => q + s[0]))", "s")]
    [InlineData("Ok(new Trio()).Then(s => Show(Writes.Sort(s, c.Key())).Map(q => q + s[0]))", "s")]
    [InlineData("GetTrio(1).Then(s => Show(s + c.Fill()).Map(q => q + s[0]))", "s")]
    [InlineData("Ok(new Trio()).Then(s => Show(s + c.Fill()).Map(q => q + s[0]))", "s")]
    public void Generate_Should_ReportTheWrite_When_AnExtensionOfAnotherTypeHasTheNameOfTheMember(
        string body,
        string site)
        => AssertWrite(body, site);

    [Theory]
    [InlineData("GetBare(1).Then(s => Show(s[c.First()]).Map(q => q + s.X))")]
    [InlineData("GetWindow(1).Then(s => Show(s[c.End()]).Map(q => q + s.X))")]
    [InlineData("GetCell(1).Then(s => Show(s.Read(c.Total())).Map(q => q + s.X))")]
    [InlineData("GetCell(1).Then(s => s.Read(c.Total()) > 0 ? Ok($\"y {s.X}\") : Ok($\"n {s.X}\"))")]
    [InlineData("GetCell(1).Then(s => Show(s.Write(c.Real())).Map(q => q + s.X))")]
    [InlineData("GetCell(1).Then(s => Show(s.Mark(c.Real())).Map(q => q + s.X))")]
    [InlineData("GetOuter(1).Then(s => Show(s.Inner.Read(c.Next().Total())).Map(q => q + s.Inner.X))")]
    [InlineData("from s in GetCell(1) let t = c.Total() from q in Show(s.Read(t)) select q + s.X")]
    [InlineData("from s in Ok(new Cell()) from q in Show(s.Read(c.Total())) select q + s.X")]
    [InlineData("from x in Ok(1) let s = c.Open() from q in Show(s.Read(c.Total())) select q + s.X")]
    [InlineData("GetCell(1).Then(s => Show(new[] { 1 }.Sum(i => s.Read(c.Total() + i))).Map(q => q + s.X))")]
    [InlineData(
        "GetCell(1).Then(s => Ok(1).Map(x => { var t = c.Total(); return s.Read(t); }).Map(q => $\"{q} {s.X}\"))")]
    [InlineData(
        "GetCell(1).Then(s => GetCrate(2).Map(d => { var t = d.Total(); return s.Read(t); }).Map(q => $\"{q} {s.X}\"))")]
    [InlineData(
        "(c.Open() is var s ? Show(1) : Show(2)).Then(x => GetCrate(2)).Then(d => Show(s.Read(d.Total()))).Map(q => q + s.X)")]
    [InlineData("GetShelf(1).Then(s => Show(s[c.End()]).Map(q => q + s.X))")]
    [InlineData("GetShelf(1).Then(s => Show(s.Read(c.Real())).Map(q => q + s.X))")]
    [InlineData("GetTrio(1).Then(s => Show(s[c.First()]).Map(q => q + s[0]))")]
    [InlineData("GetTrio(1).Then(s => Show(s[c.End()]).Map(q => q + s[0]))")]
    [InlineData("GetTrio(1).Then(s => Show(Writes.Fill(s, c.Real())).Map(q => q + s[0]))")]
    [InlineData("GetTrio(1).Then(s => Show(s + c.First()).Map(q => q + s[0]))")]
    [InlineData("from s in Ok(new Trio()) from q in Show(s + c.First()) select q + s[0]")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_TheMemberOnlyReadsTheStruct(string body)
        => AuthoredResult.AssertSameAsync<string>(CreateSource(body), "Probe.Caller");

    [Theory]
    [InlineData(
        "GetCell(1).Then(s => Show(new[] { GetNumber(2) }.Sum(n => s.Write(n.Total()))).Map(q => q + s.X))",
        "s.Write(n.Total())")]
    [InlineData("GetBare(1).Then(s => Show(s is { Length: 3 } ? 1 : 0).Map(q => q + s.X))", "Length")]
    public void Generate_Should_ReportTheWrite_When_TheCodeAroundTheUseHasToDecide(string body, string site)
        => AssertWrite(body, site);

    [Theory]
    [InlineData("GetShelf(1).Then(t => GetCell(1).Then(s => Show(t?.Take(s.Read(1))).Map(q => q + s.X)))")]
    [InlineData("GetShelf(1).Then(t => GetCell(1).Then(s => Show(t?.Take(s.Read(c.Total()))).Map(q => q + s.X)))")]
    [InlineData("GetShelf(1).Then(t => GetCell(1).Then(s => Show(t?[s.Read(1)]).Map(q => q + s.X)))")]
    [InlineData("GetCell(1).Then(s => Show(\"abc\"?.Substring(s.Read(1))).Map(q => q + s.X))")]
    [InlineData("Ok(new Cell()).Then(s => Show(\"abc\"?.Substring(s.Read(1))).Map(q => q + s.X))")]
    [InlineData("GetCell(1).Then(s => Show(\"abc\"?.Trim().Substring(s.Read(1))).Map(q => q + s.X))")]
    [InlineData(
        "GetCell(1).Then(s => Ok(1).Map(x => { var t = \"abc\"?.Substring(s.Read(1)); return t; }).Map(q => q + s.X))")]
    [InlineData("from s in GetCell(1) from q in Show(\"abc\"?.Substring(s.Read(1))) select q + s.X")]
    [InlineData("GetCell(1).Then(s => Show(c?.Self?.Apply(i => s.Read(i))).Map(q => q + s.X))")]
    [InlineData("GetTrio(1).Then(s => Show(c.Self?.Take(s)).Map(q => q + s[0]))")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_TheReadIsBehindAConditionalAccess(string body)
        => AssertRead(body);

    [Theory]
    [InlineData("GetCell(1).Then(s => Show(\"abc\"?.Substring(s.Write(1))).Map(q => q + s.X))", "s.Write(1)")]
    [InlineData(
        "GetShelf(1).Then(t => GetCell(1).Then(s => Show(t?.Take(s.Write(c.Total()))).Map(q => q + s.X)))",
        "s.Write(c.Total())")]
    [InlineData(
        "GetCell(1).Then(s => Show(c?.Self.Numbers().Select(i => s.Write(i)).First()).Map(q => q + s.X))",
        "s.Write(i)")]
    [InlineData("GetTrio(1).Then(s => Show(c.Self?.Fill(s)).Map(q => q + s[0]))", "s")]
    public void Generate_Should_ReportTheWrite_When_TheWriteIsBehindAConditionalAccess(string body, string site)
        => AssertWrite(body, site);

    [Theory]
    [InlineData("GetCell(1).Then(s => Show(new Job { Run = i => s.Read(i) }.Run(1)).Map(q => q + s.X))")]
    [InlineData("GetCell(1).Then(s => Show(new Func<int, int>[] { i => s.Read(i) }[0](1)).Map(q => q + s.X))")]
    [InlineData("GetCell(1).Then(s => Show(new[] { 1 }.Sum((i => s.Read(i)))).Map(q => q + s.X))")]
    [InlineData("GetCell(1).Then(s => Show(new[] { 1 }.Sum(c.Size > 0 ? i => s.Read(i) : i => 0)).Map(q => q + s.X))")]
    [InlineData("GetCell(1).Then(s => Show(new List<Func<int, int>> { i => s.Read(i) }[0](1)).Map(q => q + s.X))")]
    [InlineData("GetCell(1).Then(s => Show(((Func<int, int>)(i => s.Read(i)))(1)).Map(q => q + s.X))")]
    [InlineData("GetCell(1).Then(s => Show(((Func<int, int>)(i => s.Read(i)))(c.Total())).Map(q => q + s.X))")]
    [InlineData(
        "GetCell(1).Then(s => Ok(1).Map(x => { Func<int, int>[] f = [i => s.Read(i)]; return f[0](1); }).Map(q => $\"{q} {s.X}\"))")]
    [InlineData(
        "GetCell(1).Then(s => Show((c.Size switch { > 0 => (Func<int, int>)(i => s.Read(i)), _ => i => 0 })(1)).Map(q => q + s.X))")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_WiderCodeGivesTheLambdaItsType(string body)
        => AssertRead(body);

    [Theory]
    [InlineData("GetCell(1).Then(s => Show(new Job { Run = i => s.Write(i) }.Run(1)).Map(q => q + s.X))", "s.Write(i)")]
    [InlineData("GetCell(1).Then(s => Show(new[] { 1 }.Sum((i => s.Write(i)))).Map(q => q + s.X))", "s.Write(i)")]
    public void Generate_Should_ReportTheWrite_When_WiderCodeGivesTheLambdaItsType(string body, string site)
        => AssertWrite(body, site);

    [Theory]
    [InlineData(
        "GetTrio(1).Then(s => Ok(1).Map(x => { Bag b = new() { s }; return b.Sum; }).Map(q => $\"{q} {s[0]}\"))")]
    [InlineData(
        "GetTrio(1).Then(s => Ok(1).Map(x => { Bag b = new(c.Total()) { s }; return b.Sum; }).Map(q => $\"{q} {s[0]}\"))")]
    [InlineData("GetTrio(1).Then(s => Show(((Bag)new() { s }).Sum).Map(q => q + s[0]))")]
    [InlineData("GetTrio(1).Then(s => Show(new Keeper { Bag = new() { s } }.Bag.Sum).Map(q => q + s[0]))")]
    [InlineData("GetTrio(1).Then(s => Show(Writes.Count(new() { s })).Map(q => q + s[0]))")]
    public void Generate_Should_ReportTheWrite_When_ACollectionWithoutAStatedTypeAddsASpan(string body)
        => AssertWrite(body, "s");

    [Fact]
    public Task Generate_Should_GiveTheValueOfCSharp_When_ACollectionWithoutAStatedTypeAddsACopy()
        => AssertRead(
            "GetTrio(1).Then(s => Ok(1).Map(x => { CopyBag b = new() { s }; return b.Sum; }).Map(q => $\"{q} {s[0]}\"))");

    [Theory]
    [InlineData("GetTrio(1).Then(s => Show(Writes.Pack(s)).Map(q => q + s[0]))")]
    [InlineData("GetTrio(1).Then(s => Show(Writes.Wrap(s, c.Key())).Map(q => q + s[0]))")]
    public void Generate_Should_ReportTheWrite_When_TheParameterHasAConversionFromASpan(string body)
        => AssertWrite(body, "s");

    [Theory]
    [InlineData(
        "GetBare(1).Then(s => Ok(1).Map(x => { var (e, _) = c.Pair(); return s[e]; }).Map(q => $\"{q} {s.X}\"))",
        "[e]")]
    [InlineData(
        "GetBare(1).Then(s => Ok(1).Map(x => { (var e, var z) = c.Pair(); return s[e]; }).Map(q => $\"{q} {s.X}\"))",
        "[e]")]
    [InlineData(
        "GetTrio(1).Then(s => Ok(1).Map(x => { var (e, _) = (c.Part(), 1); return Writes.Fill(s[e]); }).Map(q => $\"{q} {s[0]}\"))",
        "[e]")]
    [InlineData(
        "GetTrio(1).Then(s => Ok(1).Map(x => { var (e, _) = (c.Part(), 1); s[e].Fill(7); return 1; }).Map(q => $\"{q} {s[0]}\"))",
        "[e]")]
    [InlineData(
        "GetBare(1).Then(s => Ok(1).Map(x => { switch (c.End()) { case var e: return s[e]; } }).Map(q => $\"{q} {s.X}\"))",
        "[e]")]
    [InlineData(
        "GetBare(1).Then(s => Ok(1).Map(x => { switch (c.End()) { case var e when s[e] > 0: return 1; default: return 0; } }).Map(q => $\"{q} {s.X}\"))",
        "[e]")]
    [InlineData(
        "GetBare(1).Then(s => Ok(1).Map(x => { var r = 0; foreach (var (e, _) in c.Pairs()) { r += s[e]; } return r; }).Map(q => $\"{q} {s.X}\"))",
        "[e]")]
    [InlineData(
        "GetBare(1).Then(s => Show((from i in new[] { 1 } join e in c.Ends() on 1 equals 1 select s[e]).First()).Map(q => q + s.X))",
        "[e]")]
    [InlineData(
        "GetBare(1).Then(s => Show((from i in new[] { 1 } join e in c.Ends() on 1 equals 1 into g select s[g.First()]).First()).Map(q => q + s.X))",
        "[g.First()]")]
    [InlineData(
        "GetBare(1).Then(s => Show((from i in new[] { 1 } select c.End() into e select s[e]).First()).Map(q => q + s.X))",
        "[e]")]
    public void Generate_Should_ReportTheWrite_When_TheIndexIsDeclaredFromAGuess(string body, string site)
        => AssertWrite(body, site);

    [Theory]
    [InlineData(
        "GetBare(1).Then(s => Ok(1).Map(x => { var (e, _) = (c.First(), 2); return s[e]; }).Map(q => $\"{q} {s.X}\"))")]
    [InlineData(
        "GetCell(1).Then(s => Ok(1).Map(x => { switch (c.Total()) { case var e: return s.Read(e); } }).Map(q => $\"{q} {s.X}\"))")]
    [InlineData(
        "GetBare(1).Then(s => Show((from i in new[] { 1 } join e in c.Numbers() on 1 equals 1 select s[e]).First()).Map(q => q + s.X))")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_TheIndexIsDeclaredFromAGuess(string body)
        => AssertRead(body);

    [Theory]
    [InlineData("GetTrio(1).Then(s => Show(c.Next().Fill(s)).Map(q => q + s[0]))")]
    [InlineData("Ok(new Trio()).Then(s => Show(c.Next().Fill(s)).Map(q => q + s[0]))")]
    [InlineData("GetTrio(1).Then(s => Show(c.Twin()?.Fill(s)).Map(q => q + s[0]))")]
    [InlineData(
        "GetTrio(1).Then(s => Ok(1).Map(x => { var d = c.Next(); return d.Fill(s); }).Map(q => $\"{q} {s[0]}\"))")]
    [InlineData("GetTrio(1).Then(s => from d in Ok(c.Next()) from q in Show(d.Fill(s)) select q + s[0])")]
    [InlineData("GetTrio(1).Then(s => Show(c.Next().Log($\"{s}\")).Map(q => q + s[0]))")]
    public void Generate_Should_ReportTheWrite_When_TheReceiverOfTheCallIsAGuess(string body)
        => AssertWrite(body, "s");

    [Fact]
    public Task Generate_Should_GiveTheValueOfCSharp_When_TheReceiverOfTheCallIsAGuess()
        => AssertRead("GetTrio(1).Then(s => Show(c.Next().Take(s)).Map(q => q + s[0]))");

    [Theory]
    [InlineData("GetTrio(1).Then(s => Show(Writes.Tell($\"{s}\", c.Key())).Map(q => q + s[0]))")]
    [InlineData("GetTrio(1).Then(s => Show(Writes.Tell(($\"{s}\"), c.Key())).Map(q => q + s[0]))")]
    [InlineData("GetTrio(1).Then(s => Show(Writes.Tell($\"{s}\" + $\"{1}\", c.Key())).Map(q => q + s[0]))")]
    public void Generate_Should_ReportTheWrite_When_AHandlerTakesPartOfAnInterpolatedString(string body)
        => AssertWrite(body, "s");

    [Theory]
    [InlineData("GetTrio(1).Then(s => Show($\"{s[0]}\" + $\"{c.Total()}\").Map(q => q + s[0]))")]
    [InlineData("GetTrio(1).Then(s => Show(($\"{s}\" + $\"{c.Total()}\").Length > 0).Map(q => q + s[0]))")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_AnInterpolatedStringIsJoined(string body)
        => AssertRead(body);

    [Theory]
    [InlineData("Ok(c.Spot()).Then(s => Show(s is (_, (_, _)) ? 1 : 0).Map(q => q + s.X))")]
    [InlineData("Ok(c.Spot()).Then(s => Show(s switch { (_, (_, _)) => 1, _ => 0 }).Map(q => q + s.X))")]
    [InlineData("Ok(c.Spot()).Then(s => Show((s, 1) is ((_, (_, _)), 1) ? 1 : 0).Map(q => q + s.X))")]
    // C# reads these from a copy. A part of a guessed type can still be null, so Foam does not decide it.
    [InlineData("from x in Ok(1) let s = c.Spot() from q in Show(s is (_, (_, _)) ? 1 : 0) select q + s.X")]
    [InlineData("from x in Ok(1) let s = c.Spot() from q in Show(s is var (_, (_, _)) ? 1 : 0) select q + s.X")]
    public void Generate_Should_ReportTheWrite_When_ADiscardedPartOfAGuessCanBeNull(string body)
        => AssertWrite(body, "(_, (_, _))");

    [Fact]
    public Task Generate_Should_GiveTheValueOfCSharp_When_ThePatternOnAGuessOnlyHasDiscards()
        => AssertRead("Ok(c.Spot()).Then(s => Show(s is (_, _) ? 1 : 0).Map(q => q + s.X))");

    private static void AssertWrite(string body, string site)
    {
        // act
        var run = new CompilationTest(CreateSource(body)).Run(true);

        // assert
        var token = TestContext.Current.CancellationToken;
        var error = Assert.Single(
            run.GeneratorDiagnostics,
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var authored = error.Location.SourceTree!;
        Assert.Equal(("FOAM201", site), (error.Id, authored.GetText(token).ToString(error.Location.SourceSpan)));
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(token),
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Location.SourceTree == authored);
    }

    private static Task AssertRead(string body)
        => AuthoredResult.AssertSameAsync<string>(CreateSource(body), "Probe.Caller");

    private static string CreateSource(string body) => Source.Replace("{BODY}", $"GetCrate(Id).Then(c => {body})");
}
