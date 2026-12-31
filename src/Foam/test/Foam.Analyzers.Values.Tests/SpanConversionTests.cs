namespace Foam.Analyzers.Tests;

/// <summary>
/// C# converts a variable of an inline array to a <c>Span&lt;T&gt;</c> of its own storage, also on the way to a type
/// that declares a conversion from a span. A copied expression would then write a copy of the value.
/// </summary>
public sealed class SpanConversionTests
{
    private const string Source = """
        using System;
        using System.Collections;
        using System.Collections.Generic;
        using System.Linq;
        using System.Runtime.CompilerServices;
        using System.Runtime.InteropServices;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static Probe.SExtensions;

        namespace Probe;

        [InlineArray(3)]
        public struct Trio { private int _first; }

        public struct Bag
        {
            public int Sum;
            public static implicit operator Bag(Span<int> items) { items[0] = 7; return new(); }
            public static bool operator ==(Bag left, Bag right) => true;
            public static bool operator !=(Bag left, Bag right) => false;
            public override bool Equals(object? other) => false;
            public override int GetHashCode() => 0;
        }
        public class Mule
        {
            public int Sum;
            public static explicit operator Mule(Span<int> items) { items[0] = 7; return new(); }
        }
        public struct Sly
        {
            public int Sum;
            public static implicit operator Sly(Span<int> items) { items[0] = 7; return new(); }
            public static explicit operator Sly(Trio items) => new() { Sum = items[0] };
        }
        public ref struct Lens
        {
            private Span<int> _items;
            public int Write() => _items[0] = 7;
            public static implicit operator Lens(Span<int> items) => new() { _items = items };
        }
        public struct Glance
        {
            public int Sum;
            public static implicit operator Glance(ReadOnlySpan<int> items) => new() { Sum = items[0] };
        }
        public struct Copied
        {
            public int Sum;
            public static implicit operator Copied(Trio items) { items[0] = 7; return new(); }
        }
        public interface IMade<T> where T : IMade<T> { static abstract implicit operator T(Span<int> items); }
        public struct Made : IMade<Made>
        {
            public static implicit operator Made(Span<int> items) { items[0] = 7; return new(); }
        }
        [InterpolatedStringHandler]
        public struct Handler
        {
            public Handler(int literal, int formatted) { }
            public void AppendFormatted(Bag bag) { }
        }
        public sealed class Holder
        {
            public Bag Bag;
            public Holder() { }
            public Holder(Bag bag) { }
            public int this[Bag bag] => 1;
            public int Read(Bag bag) => 1;
        }
        public sealed class Bags : IEnumerable
        {
            public int Count;
            public void Add(Bag bag) => Count++;
            public IEnumerator GetEnumerator() => throw new NotSupportedException();
        }
        public sealed class Source
        {
            public int Sum;
            public Source Select(Func<int, Bag> read) { Sum = read(1).Sum; return this; }
        }

        public sealed record Crate(int Size)
        {
            public bool Flag() => true;
            public Trio Three() => new();
            public Span<int> Items() => new int[3];
        }

        public static class Uses
        {
            private static readonly int[] _slots = new int[9];
            public static ref int Slot(Trio key) => ref _slots[key[0]];
            public static ref int First(this in Trio items) => ref Unsafe.AsRef(in items[0]);
            public static ref readonly int Peek(in Trio items) => ref items[0];
            public static int Fill(Span<int> items, int value) => items[0] = value;
            public static int Look(ReadOnlySpan<int> items) => items[0];
            public static int Count(Bag bag) => 1;
            public static int CountIn(in Bag bag) => 1;
            public static int CountReadOnly(ref readonly Bag bag) => 1;
            public static int CountAll(params Bag[] bags) => bags.Length;
            public static int CountSpan(params ReadOnlySpan<Bag> bags) => bags.Length;
            public static int CountMaybe(Bag? bag) => 1;
            public static int CountPair((Bag, int) pair) => 1;
            public static int CountMade(Func<Bag> make) => make().Sum;
            public static int Either(Trio items) => items[0];
            public static int Either(Bag bag) => 1;
            public static int Write(Lens lens) => lens.Write();
            public static int Read(Glance glance) => glance.Sum;
            public static int ReadCopy(Copied copied) => copied.Sum;
            public static int ReadIn(in Trio items) => items[0];
            public static int ReadReadOnly(ref readonly Trio items) => items[0];
            public static int ReadAll(params Trio[] items) => items.Length;
            public static int ReadMade(Func<Trio> make) => make()[0];
            public static int Only<T>(T value) => 1;
            public static int Tell(Handler text) => 1;
        }

        public static partial class S
        {
            [Step] public partial record GetCrate(int Id) { private Crate Execute() => new(Id); }
            [Step] public partial record GetTrio(int Id) { private Trio Execute() => new(); }
            [Step] public partial record Show(object? Value) { private string Execute() => "" + Value; }
            [Step] public partial record ShowTrio(Trio Value) { private string Execute() => "" + Value[0]; }
            [Step] public partial record ShowBag(int Id, Bag Value) { private string Execute() => "" + Value.Sum; }
            [Step] public partial record ShowSly(Sly Value) { private string Execute() => "" + Value.Sum; }
            [Step] public partial record ShowSlyPair((Sly, int) Value) { private string Execute() => "" + Value.Item2; }
            [Step] public partial record ShowSlyMaybe(Sly? Value) { private string Execute() => "" + Value?.Sum; }
            [Step] public partial record ShowMade(Func<Bag> Value) { private string Execute() => "" + Value().Sum; }
            [Step] public partial record ShowAny<T>(T Value) { private string Execute() => "" + Value; }
        }
        [Step] public partial record Caller(int Id) { private IStep<string> Execute() => {BODY}; }
        """;

    [Theory]
    [InlineData("((Bag)s).Sum")]
    [InlineData("((Bag?)s).HasValue")]
    [InlineData("((Mule)s).Sum")]
    [InlineData("((Lens)s).Write()")]
    [InlineData("((ValueTuple<Bag, int>)(s, 1)).Item2")]
    [InlineData("Uses.Fill((Span<int>)s, 7)")]
    public void Generate_Should_ReportTheWrite_When_ACastTakesASpan(string value) => AssertWrite(value);

    [Fact]
    public void Generate_Should_ReportTheWrite_When_TheOperandOfTheCastHasParentheses()
        => AuthoredResult.AssertWrite(
            CreateSource("GetTrio(1).Then(s => Show(((Bag)(s)).Sum).Map(q => q + s[0]))"),
            "(s)");

    [Theory]
    [InlineData("Uses.Fill(c.Flag() ? s : default(Span<int>), 7)")]
    [InlineData("Uses.Fill(c.Flag() ? s : c.Items(), 7)")]
    [InlineData("Uses.Fill(c.Flag() switch { true => s, _ => default(Span<int>) }, 7)")]
    [InlineData("Uses.Fill((c.Flag() ? (c.Flag() ? s : default(Span<int>)) : default), 7)")]
    [InlineData("(c.Flag() ? s : default(Span<int>))[0] = 7")]
    [InlineData("(c.Flag() ? s : new Bag()).Sum")]
    public void Generate_Should_ReportTheWrite_When_AnotherBranchMakesASpan(string value) => AssertWrite(value);

    [Theory]
    [InlineData("Uses.Count(s)")]
    [InlineData("Uses.Count(bag: s)")]
    [InlineData("Uses.CountIn(s)")]
    [InlineData("Uses.CountReadOnly(s)")]
    [InlineData("Uses.CountAll(new Bag(), s)")]
    [InlineData("Uses.CountSpan(new Bag(), s)")]
    [InlineData("Uses.CountMaybe(s)")]
    [InlineData("Uses.CountPair((s, 1))")]
    [InlineData("Uses.CountAll([s])")]
    [InlineData("Uses.CountMade(() => s)")]
    [InlineData("Uses.CountMade(() => { return s; })")]
    [InlineData("Uses.Write(s)")]
    [InlineData("Uses.Only<Bag>(s)")]
    [InlineData("Uses.Tell($\"{s}\")")]
    [InlineData("((Func<Bag, int>)(b => 1))(s)")]
    [InlineData("new Holder(s).Bag.Sum")]
    [InlineData("new Holder()[s]")]
    [InlineData("new Holder()?.Read(s)")]
    [InlineData("new Holder { Bag = s }.Bag.Sum")]
    [InlineData("new Bags { s }.Count")]
    [InlineData("new Dictionary<int, Bag> { [1] = s }.Count")]
    [InlineData("new Bag[] { s }.Length")]
    [InlineData("new[] { 1 }.Select<int, Bag>(i => s).Count()")]
    [InlineData("(from i in new Source() select s).Sum")]
    // The seed gives the type of the result before C# reads the lambda.
    [InlineData("new[] { 1 }.Aggregate(new Bag(), (a, i) => s).Sum")]
    [InlineData("new[] { 1 }.Aggregate(new Bag(), (a, i) => s, r => r.Sum)")]
    [InlineData("s == new Bag()")]
    public void Generate_Should_ReportTheWrite_When_TheTargetConvertsFromASpan(string value) => AssertWrite(value);

    [Theory]
    [InlineData("Bag b = s; return b.Sum;")]
    [InlineData("Bag b; b = s; return b.Sum;")]
    [InlineData("Bag? b = null; b ??= s; return 1;")]
    [InlineData("Bag? b = null; return (b ?? s).Sum;")]
    [InlineData("(Bag b, int n) = (s, 1); return n;")]
    [InlineData("List<Bag> b = [s]; return b.Count;")]
    [InlineData("Holder b = new(s); return b.Bag.Sum;")]
    [InlineData("Bag F() => s; return F().Sum;")]
    [InlineData("IEnumerable<Bag> F() { yield return s; } return F().Count();")]
    [InlineData("var f = Bag () => s; return f().Sum;")]
    [InlineData("T F<T>() where T : IMade<T> => (T)s; return F<Made>().GetHashCode() * 0;")]
    [InlineData("foreach (ref var i in s) { i = 7; } return 1;")]
    public void Generate_Should_ReportTheWrite_When_AStatementConvertsToASpan(string statements)
        => AssertWrite($"Ok(1).Map(x => {{ {statements} }})", isStep: true);

    [Theory]
    [InlineData("ShowBag(1, s)")]
    [InlineData("S.ShowBag(1, s)")]
    [InlineData("S.ShowBag(value: s, id: 1)")]
    [InlineData("Probe.S.ShowBag(1, c.Flag() ? s : new Bag())")]
    [InlineData("S.ShowMade(() => s)")]
    [InlineData("S.ShowAny<Bag>(s)")]
    [InlineData("new S.ShowBag(1, s)")]
    // The call cannot use the explicit operator, which would take a copy.
    [InlineData("ShowSly(s)")]
    [InlineData("S.ShowSly(s)")]
    [InlineData("S.ShowSlyPair((s, 1))")]
    [InlineData("S.ShowSlyMaybe(s)")]
    [InlineData("Show(1).Map<string, Bag>(x => s)")]
    public void Generate_Should_ReportTheWrite_When_AnInputOfAStepConvertsFromASpan(string step)
        => AssertWrite(step, isStep: true);

    // C# picks the overload of GetReference for a ReadOnlySpan, which still gives a reference that can write.
    [Theory]
    [InlineData("MemoryMarshal.GetReference<int>(s) = 7")]
    [InlineData("MemoryMarshal.GetReference<int>(s)++")]
    [InlineData("MemoryMarshal.GetReference((ReadOnlySpan<int>)s) = 7")]
    [InlineData("(MemoryMarshal.GetReference<int>(s)) += 7")]
    [InlineData("MemoryMarshal.GetReference(c.Flag() ? s : default(ReadOnlySpan<int>)) = 7")]
    [InlineData("MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference<int>(s), 3)[0] = 7")]
    [InlineData("Unsafe.Add(ref MemoryMarshal.GetReference<int>(s), 0) = 7")]
    [InlineData("(Unsafe.AsRef(in s) = default)[0]")]
    [InlineData("Unsafe.AsRef(in s)[0] = 7")]
    [InlineData("s.First() = 7")]
    public void Generate_Should_ReportTheWrite_When_ACallReturnsAReferenceToTheValue(string value)
        => AssertWrite(value);

    [Fact]
    public void Generate_Should_ReportTheWrite_When_ACallReturnsAReferenceToAnElement()
        => AuthoredResult.AssertWrite(
            CreateSource("GetTrio(1).Then(s => Show(Unsafe.AsRef(in s[0]) = 7).Map(q => q + s[0]))"),
            "s[0]");

    [Theory]
    [InlineData("Unsafe.AsRef(in s).Sum = 7", "s")]
    [InlineData("Unsafe.AsRef(in s.Sum) = 7", "s.Sum")]
    public void Generate_Should_ReportTheWrite_When_ACallReturnsAReferenceToAStruct(string value, string site)
        => AuthoredResult.AssertWrite(
            CreateSource($"Ok(new Bag()).Then(s => Show({value}).Map(q => q + s.Sum))"),
            site);

    [Theory]
    [InlineData("Ok(1).Map(x => { ref var i = ref MemoryMarshal.GetReference<int>(s); i = 7; return 1; })")]
    [InlineData("Ok(1).Map(x => { ref int i = ref s.First(); i = 7; return 1; })")]
    public void Generate_Should_ReportTheWrite_When_ALocalKeepsTheReference(string step)
        => AssertWrite(step, isStep: true);

    [Theory]
    [InlineData("MemoryMarshal.GetReference<int>(s)")]
    [InlineData("MemoryMarshal.GetReference((ReadOnlySpan<int>)s) + 1")]
    [InlineData("MemoryMarshal.GetReference<int>(s).ToString()")]
    [InlineData("Unsafe.AsRef(in s)[0]")]
    [InlineData("Unsafe.AsRef(in s[0])")]
    [InlineData("s.First()")]
    [InlineData("Uses.Peek(in s)")]
    // The call takes a copy.
    [InlineData("Uses.Slot(s) = 0")]
    [InlineData("Uses.Slot(s) = s[0]")]
    [InlineData("c.Items()[MemoryMarshal.GetReference<int>(s)] = 7")]
    [InlineData("CollectionsMarshal.GetValueRefOrAddDefault(new Dictionary<int, int>(), s[0], out _) = 7")]
    public async Task Generate_Should_GiveTheValueOfCSharp_When_NothingWritesTheReference(string value)
        => await AssertReadAsync($"Show({value})");

    // The operator of the struct gives a span of an array that every copy shares.
    [Fact]
    public Task Generate_Should_GiveTheValueOfCSharp_When_AnOperatorGivesTheSpan()
        => AuthoredResult.AssertSameAsync<string>(
            CreateSource(
                "Ok(new ArraySegment<int>(new int[3])).Then(s => "
                    + "Show(MemoryMarshal.GetReference((ReadOnlySpan<int>)s) = 7).Map(q => q + s[0]))"),
            "Probe.Caller");

    [Theory]
    [InlineData("Ok(1).Map(x => { ref readonly var i = ref MemoryMarshal.GetReference<int>(s); return i; })")]
    [InlineData("Ok(1).Map(x => { var i = MemoryMarshal.GetReference<int>(s); i = 7; return i; })")]
    [InlineData("Ok(1).Map(x => { var j = 1; return x > 0 ? ref MemoryMarshal.GetReference<int>(s) : ref j; })")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_ALocalOnlyReadsTheReference(string step)
        => AssertReadAsync(step);

    // C# reads the value in these, but the check rejects them.
    [Theory]
    // The other branch makes the conditional a span of the variable, and an index into a span can also write it.
    [InlineData("(c.Flag() ? s : c.Items())[0]")]
    // The call makes a step that is not a part of the plan, so the plan does not know the type of its input.
    [InlineData("new[] { 1 }.Select(i => S.ShowTrio(s)).Count()")]
    public void Generate_Should_ReportAWrite_When_ItCannotTellThatTheCodeOnlyReads(string value) => AssertWrite(value);

    [Theory]
    [InlineData("((Glance)s).Sum")]
    [InlineData("((Copied)s).Sum")]
    [InlineData("((Sly)s).Sum")]
    [InlineData("((Trio)s)[0]")]
    [InlineData("((object)s) != null")]
    [InlineData("(s as object) != null")]
    [InlineData("(s as Trio?).HasValue")]
    [InlineData("Uses.Look((ReadOnlySpan<int>)s)")]
    [InlineData("Uses.Look(s)")]
    [InlineData("Uses.Look(c.Flag() ? s : default(ReadOnlySpan<int>))")]
    [InlineData("Uses.Look(c.Flag() switch { true => s, _ => default(ReadOnlySpan<int>) })")]
    [InlineData("(c.Flag() ? s : new Glance()).Sum")]
    [InlineData("(c.Flag() ? s : c.Three())[0]")]
    [InlineData("Uses.ReadIn(c.Flag() ? s : default)")]
    [InlineData("c.Flag() ? s : \"none\"")]
    [InlineData("Uses.Either(s)")]
    [InlineData("Uses.Read(s)")]
    [InlineData("Uses.ReadCopy(s)")]
    [InlineData("Uses.ReadIn(s)")]
    [InlineData("Uses.ReadIn(in s)")]
    [InlineData("Uses.ReadReadOnly(in s)")]
    [InlineData("Uses.ReadAll(s, s)")]
    [InlineData("Uses.ReadAll([s])")]
    [InlineData("Uses.ReadMade(() => s)")]
    [InlineData("Uses.Only(s)")]
    [InlineData("new List<Trio> { s }.Count")]
    [InlineData("new[] { 1 }.Select(i => s).First()[0]")]
    [InlineData("(from i in new[] { 1 } select s).First()[0]")]
    [InlineData("new[] { 1 }.Aggregate(new Trio(), (a, i) => s)[0]")]
    [InlineData("new[] { 1 }.Aggregate(s, (a, i) => a)[0]")]
    [InlineData("$\"{s}\"")]
    // C# copies the elements of the tuples before it converts them.
    [InlineData("(s, 1) == (new Bag(), 1)")]
    public async Task Generate_Should_GiveTheValueOfCSharp_When_NothingTakesASpan(string value)
    {
        await AssertReadAsync($"Show({value})");
        await AssertReadAsync($"S.Show({value})");
    }

    [Theory]
    [InlineData("Ok(1).Map(x => { Trio b = s; b[0] = 9; return 1; })")]
    [InlineData("Ok(1).Map(x => { Glance b = s; return b.Sum; })")]
    [InlineData("Ok(1).Map(x => { Trio F() => s; return F()[0]; })")]
    // The span has a copy as its element.
    [InlineData("Ok(1).Map(x => { Span<Trio> all = [s]; all[0][0] = 7; return all.Length; })")]
    [InlineData("Ok(1).Map(x => s).Map(t => t[0])")]
    [InlineData("Show(1).Map(x => c.Flag() ? s : c.Three()).Map(t => t[0])")]
    [InlineData("Ok(1).Then(x => Show(x)).Map(x => s).Map(t => t[0])")]
    [InlineData("Ok<Trio>(c.Flag() ? s : default).Map(t => t[0])")]
    [InlineData("ShowTrio(s)")]
    [InlineData("S.ShowTrio(c.Flag() ? s : c.Three())")]
    [InlineData("S.ShowTrio(value: s)")]
    [InlineData("S.ShowAny<Trio>(s)")]
    [InlineData("new S.ShowTrio(s)")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_AStepReadsTheValue(string step) => AssertReadAsync(step);

    [Fact]
    public Task Generate_Should_GiveTheValueOfCSharp_When_MapConvertsItsOwnInput()
        => AuthoredResult.AssertSameAsync<string>(
            CreateSource("GetTrio(1).Map(s => Uses.Count(s) + s[0]).Then(q => Show(q))"),
            "Probe.Caller");

    // The type of the value is known in the second composition before the factories exist, and unknown in the first.
    private static void AssertWrite(string value, bool isStep = false)
    {
        var step = isStep ? value : $"Show({value})";
        AuthoredResult.AssertWrite(CreateSource($"GetTrio(1).Then(s => {Read(step)})"), "s");
        AuthoredResult.AssertWrite(CreateSource($"Ok(new Trio()).Then(s => {Read(step)})"), "s");
    }

    private static async Task AssertReadAsync(string step)
    {
        await AuthoredResult.AssertSameAsync<string>(
            CreateSource($"GetTrio(1).Then(s => {Read(step)})"),
            "Probe.Caller");
        await AuthoredResult.AssertSameAsync<string>(
            CreateSource($"Ok(new Trio()).Then(s => {Read(step)})"),
            "Probe.Caller");
    }

    private static string Read(string step) => step + ".Map(q => $\"{q} {s[0]}\")";

    private static string CreateSource(string body) => Source.Replace("{BODY}", $"GetCrate(Id).Then(c => {body})");
}
