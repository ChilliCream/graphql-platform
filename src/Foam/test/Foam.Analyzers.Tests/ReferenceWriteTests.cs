using Microsoft.CodeAnalysis;
using Xunit.Sdk;

namespace Foam.Analyzers.Tests;

/// <summary>
/// C# gives a readable reference to a variable to an <c>in</c> parameter, a <c>ReadOnlySpan&lt;T&gt;</c> or a
/// <c>ref readonly</c> local, and code such as <c>Unsafe.AsRef</c> makes a writable one of it. A copied expression
/// would then write a copy of the value.
/// </summary>
public sealed class ReferenceWriteTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Diagnostics.CodeAnalysis;
        using System.Linq;
        using System.Runtime.CompilerServices;
        using System.Runtime.InteropServices;
        using System.Runtime.Intrinsics;
        using Foam;
        using static Foam.Flow;
        using static Probe.Steps;

        namespace Probe;

        [InlineArray(3)]
        public struct Trio { private int _first; }
        public sealed class Box { public int A; }
        public struct Cell
        {
            public int X;
            public string? Name;
            public readonly Trio Locked;
            public Box? Box;
            public int Bump() => ++X;
            public readonly int Peek() => X;
            [UnscopedRef] public readonly ref readonly int Look() => ref X;
            [UnscopedRef] public readonly ref readonly int First => ref X;
            public void Deconstruct(out int first, out int second) => first = second = ++X;
        }
        public ref struct Slot
        {
            private ref int _value;
            public Slot(in int value) => _value = ref Unsafe.AsRef(in value);
            public readonly ref int Value => ref _value;
            public readonly int Write() => _value = 7;
        }
        public ref struct Window
        {
            private readonly Span<int> _items;
            public Window(in int value) => _items = new(ref Unsafe.AsRef(in value));
            public readonly int Write() => _items[0] = 7;
        }
        public readonly ref struct View
        {
            private readonly ReadOnlySpan<int> _items;
            public View(ReadOnlySpan<int> items) => _items = items;
            public int Sum => _items[0] + _items[1];
            public ReadOnlySpan<int> Items => _items;
            public void Deconstruct(out ReadOnlySpan<int> head, out int count) { head = _items; count = _items.Length; }
        }
        public ref struct Parts
        {
            private ReadOnlySpan<int> _rest;
            public Parts(ReadOnlySpan<int> items) { _rest = items; Current = default; }
            public ReadOnlySpan<int> Current { get; private set; }
            public Parts GetEnumerator() => this;
            public bool MoveNext()
            {
                Current = _rest.IsEmpty ? default : _rest[..1];
                _rest = _rest.IsEmpty ? default : _rest[1..];
                return !Current.IsEmpty;
            }
        }
        public ref struct Pairs
        {
            private readonly ReadOnlySpan<int> _items;
            private bool _isRead;
            public Pairs(ReadOnlySpan<int> items) => _items = items;
            public readonly View Current => new(_items);
            public Pairs GetEnumerator() => this;
            public bool MoveNext() => !_isRead && (_isRead = true);
        }
        public ref struct Holder
        {
            public ReadOnlySpan<int> Items;
            public ref readonly int One;
            public void Set(ReadOnlySpan<int> items) => Items = items;
            public void Point([UnscopedRef] in int item) => One = ref item;
        }
        public sealed class Table
        {
            private readonly int[] _slots = new int[3];
            public ref int this[in Cell key] => ref Unsafe.AsRef(in key.X);
            public ref int this[int key] => ref _slots[key];
        }
        public sealed record Crate(int Size)
        {
            private readonly Box _box = new();
            public Span<int> Open(in Cell cell) => new(ref Unsafe.AsRef(in cell.X));
            public Box Find(Cell cell) => _box;
            public string Text(Cell cell) => "t" + cell.X;
            public unsafe int* Address(in Cell cell) => (int*)Unsafe.AsPointer(ref Unsafe.AsRef(in cell.X));
            public Parts Split(ReadOnlySpan<int> items) => new(items);
        }
        public static class Uses
        {
            public static ref readonly int Peek(in Cell cell) => ref cell.X;
            public static Span<int> Open(in Cell cell) => new(ref Unsafe.AsRef(in cell.X));
            public static Span<int> Writable(this in Cell cell) => new(ref Unsafe.AsRef(in cell.X));
            public static void Split(ReadOnlySpan<int> items, out ReadOnlySpan<int> first) => first = items[..2];
            public static void Deconstruct(
                this ReadOnlySpan<int> items,
                out ReadOnlySpan<int> head,
                out ReadOnlySpan<int> tail)
            {
                head = items[..1];
                tail = items[1..];
            }
            public static unsafe int* Address(in Cell cell) => (int*)Unsafe.AsPointer(ref Unsafe.AsRef(in cell.X));
            public static int Increase(this ref Cell cell) => ++cell.X;
            public static int Fill(Span<int> items, int value) => items[0] = value;
            public static int Sum(ReadOnlySpan<int> items) => items[0] + items[1];
        }

        public sealed class Writable;
        [Step] public partial record GetCrate(int Id) { private Crate Execute() => new(Id); }
        [Step] public partial record Echo<T>(T Value) { private T Execute() => Value; }
        [Step] public partial record Show(object? Value) { private string Execute() => "" + Value; }
        [Step] public partial record Check([Proves<Writable>] Cell Cell) { private Result<Unit> Execute() => Ok(); }
        [Step] public partial record Save([Requires<Writable>] Cell Cell) { private string Execute() => "" + Cell.X; }
        [Step] public partial record Caller(int Id) { private IStep<string> Execute() => {BODY}; }
        """;

    private const string Cell = "new Cell { Name = \"a\", Box = new() }";

    [Theory]
    [InlineData("Unsafe.AsRef(in s).Bump()", "s")]
    [InlineData("Unsafe.AsRef(in s).Increase()", "s")]
    [InlineData("Unsafe.AsRef(in s) = default", "s")]
    [InlineData("Unsafe.AsRef(in s.Name) = \"b\"", "s.Name")]
    [InlineData("Unsafe.AsRef(in s.Locked)[0] = 7", "s.Locked")]
    [InlineData("MemoryMarshal.GetReference(s.Locked[..2]) = 7", "s.Locked")]
    [InlineData("Unsafe.AsRef(in Uses.Peek(in s)) = 7", "s")]
    [InlineData("Unsafe.AsRef(in s.Look()) = 7", "s")]
    [InlineData("Unsafe.AsRef(in s.First) = 7", "s")]
    [InlineData("Uses.Open(in s)[0] = 7", "s")]
    [InlineData("Uses.Open(s)[0]++", "s")]
    [InlineData("s.Writable()[0] = 7", "s")]
    [InlineData("Uses.Fill(Uses.Open(in s), 7)", "s")]
    [InlineData("c.Open(s).TryCopyTo(default) ? 1 : c.Open(s)[0] = 7", "s")]
    [InlineData("new Table()[in s] = 7", "s")]
    [InlineData("new Slot(in s.X).Value = 7", "s.X")]
    [InlineData("new Slot(in s.X).Write()", "s.X")]
    [InlineData("new Window(in s.X).Write()", "s.X")]
    [InlineData("MemoryMarshal.GetReference(new ReadOnlySpan<int>(in s.X)) = 7", "s.X")]
    [InlineData("MemoryMarshal.GetReference(MemoryMarshal.CreateReadOnlySpan(in s.X, 1)) = 7", "s.X")]
    public void Generate_Should_ReportTheWrite_When_AReferenceToAStructWrites(string value, string site)
        => AssertWrite(Cell, $"Show({value})", site);

    [Theory]
    [InlineData("Uses.Open(in s).Clear();")]
    [InlineData("c.Open(s).Fill(7);")]
    [InlineData("var r = s.Writable(); r[0]++;")]
    [InlineData("ref readonly var r = ref Uses.Peek(in s); Unsafe.AsRef(in r) = 7;")]
    [InlineData("var o = 1; ref readonly var r = ref o; r = ref Uses.Peek(in s); Unsafe.AsRef(in r) = 7;")]
    [InlineData("var o = 1; (x > 0 ? ref Unsafe.AsRef(in Uses.Peek(in s)) : ref o) = 7;")]
    [InlineData("unsafe { fixed (int* p = &Uses.Peek(in s)) { *p = 7; } }")]
    [InlineData("unsafe { fixed (int* p = &Uses.Peek(in s)) { p[0]++; } }")]
    [InlineData("unsafe { *Uses.Address(in s) = 7; }")]
    [InlineData("unsafe { *c.Address(in s) = 7; }")]
    [InlineData("unsafe { *(c.Address(in s) + 0) = 7; }")]
    [InlineData("unsafe { int* p; p = c.Address(in s); p += 0; *p = 7; }")]
    [InlineData(
        "ref readonly int F() => ref MemoryMarshal.CreateReadOnlySpan(in Uses.Peek(in s), 1)[0];"
            + " Unsafe.AsRef(in F()) = 7;")]
    [InlineData(
        "ReadOnlySpan<int> F() => MemoryMarshal.CreateReadOnlySpan(in Uses.Peek(in s), 1);"
            + " Unsafe.AsRef(in F()[0]) = 7;")]
    public void Generate_Should_ReportTheWrite_When_ABlockWritesAReferenceToAStruct(string block)
        => AssertWrite(Cell, Run(block), "s");

    [Theory]
    [InlineData("ReadOnlySpan<int> r = s; MemoryMarshal.GetReference(r) = 7;")]
    [InlineData("MemoryMarshal.GetReference(((ReadOnlySpan<int>)s).Slice(0, 2)) = 7;")]
    [InlineData("scoped ReadOnlySpan<int> r = default; r = s; var t = r[..2]; Unsafe.AsRef(in t[0]) = 7;")]
    [InlineData("ReadOnlySpan<int> r = s; MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(r), 3)[0] = 7;")]
    [InlineData("ReadOnlySpan<int> r = s; Unsafe.As<ReadOnlySpan<int>, Span<int>>(ref r)[0] = 7;")]
    [InlineData("if ((ReadOnlySpan<int>)s is var r) { MemoryMarshal.GetReference(r) = 7; }")]
    [InlineData("Uses.Split(s, out var r); Unsafe.AsRef(in r[0]) = 7;")]
    [InlineData("var v = new View(s); Unsafe.AsRef(in v.Items[0]) = 7;")]
    [InlineData("var h = new Holder { Items = s }; MemoryMarshal.GetReference(h.Items) = 7;")]
    [InlineData("unsafe { fixed (int* p = (ReadOnlySpan<int>)s) { new Span<int>(p, 3)[0] = 7; } }")]
    [InlineData("foreach (ref var i in Unsafe.AsRef(in s)) { i = 7; }")]
    [InlineData("foreach (ref readonly var i in s) { Unsafe.AsRef(in i) = 7; }")]
    [InlineData("foreach (ref readonly var i in (ReadOnlySpan<int>)s) { Unsafe.AsRef(in i) = 7; }")]
    [InlineData("Uses.Fill(Unsafe.AsRef(in s), 7);")]
    [InlineData("unsafe { fixed (int* p = (ReadOnlySpan<int>)s) { *p = 7; } }")]
    [InlineData("unsafe { fixed (int* p = (ReadOnlySpan<int>)s) { var i = p; *i++ = 7; } }")]
    [InlineData("ReadOnlySpan<int> r = s; var (head, tail) = r; MemoryMarshal.GetReference(head) = 7;")]
    [InlineData("foreach (var part in new Parts(s)) { MemoryMarshal.GetReference(part) = 7; }")]
    [InlineData("foreach (var part in c.Split(s)) { MemoryMarshal.GetReference(part) = 7; }")]
    [InlineData("foreach (var (head, _) in new Pairs(s)) { MemoryMarshal.GetReference(head) = 7; }")]
    [InlineData("ReadOnlySpan<int> r = s; ref var first = ref MemoryMarshal.GetReference(r); first = 7;")]
    // A ref argument can write, whatever the parameter is.
    [InlineData("ReadOnlySpan<int> r = s; _ = Vector64.LoadUnsafe(ref MemoryMarshal.GetReference(r));")]
    public void Generate_Should_ReportTheWrite_When_ASpanOfAnInlineArrayWrites(string block)
        => AssertWrite("new Trio()", Run(block), "s");

    [Theory]
    [InlineData("new string('a', 2)", "Unsafe.AsRef(in s) = \"b\"")]
    [InlineData("new string('a', 2)", "MemoryMarshal.GetReference(new ReadOnlySpan<string>(in s)) = \"b\"")]
    [InlineData("new int[3]", "Unsafe.AsRef(in s) = new int[1]")]
    [InlineData("(int?)1", "Unsafe.AsRef(in Nullable.GetValueRefOrDefaultRef(in s)) = 7")]
    public void Generate_Should_ReportTheWrite_When_AReferenceGetsAnotherValue(string source, string value)
        => AssertWrite(source, $"Show({value})", "s");

    [Theory]
    [InlineData("(MemoryMarshal.GetReference((ReadOnlySpan<int>)s) = 7) == 7")]
    [InlineData("(ReadOnlySpan<int>)s is var r && (MemoryMarshal.GetReference(r) = 7) == 7")]
    public void Generate_Should_ReportTheWrite_When_AConditionWritesASpan(string condition)
        => AssertWrite("new Trio()", $"({condition} ? Show(1) : Show(2))", "s");

    [Theory]
    [InlineData("Unsafe.AsRef(in s).Peek()")]
    [InlineData("Unsafe.AsRef(in s).X")]
    [InlineData("Unsafe.AsRef(in s).Locked[0]")]
    [InlineData("Unsafe.AsRef(in s).Box!.A = 7")]
    // C# matches a copy of what the call returns.
    [InlineData("Unsafe.AsRef(in s) is (1, _)")]
    [InlineData("Uses.Peek(in s) + s.Look() + s.First")]
    [InlineData("Uses.Open(in s)[0] + Uses.Open(in s).Length + c.Open(s).ToArray().Length")]
    [InlineData("Uses.Sum(MemoryMarshal.CreateReadOnlySpan(in s.X, 2)[..1].ToArray().Append(1).ToArray())")]
    [InlineData("new Slot(in s.X).Value + 1")]
    [InlineData("new Table()[in s]")]
    [InlineData("new Table()[s.X] = 7")]
    [InlineData("c.Text(s).Trim() + s.Name!.Trim() + s.ToString()!.Trim()")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_TheCodeOnlyReadsTheStruct(string value)
        => AssertReadAsync(Cell, $"Show({value})", "s.X + s.Box!.A");

    [Theory]
    [InlineData("var n = 0; foreach (ref readonly var i in s) { n += i; }")]
    [InlineData("var n = 0; foreach (var i in (ReadOnlySpan<int>)s) { n += i; }")]
    [InlineData("ReadOnlySpan<int> r = s; var t = r.Slice(1); _ = t[0] + r.ToArray().Length + new View(r).Sum;")]
    [InlineData("ReadOnlySpan<int> r = s; r = r[1..]; ref readonly var i = ref MemoryMarshal.GetReference(r); _ = i;")]
    [InlineData("unsafe { fixed (int* p = (ReadOnlySpan<int>)s) { _ = p[0] + *p; } }")]
    [InlineData("unsafe { fixed (int* p = (ReadOnlySpan<int>)s) { _ = *(p + 1); } }")]
    [InlineData("unsafe { fixed (int* p = (ReadOnlySpan<int>)s) { for (var i = p; i < p + 3; i++) { _ = *i; } } }")]
    [InlineData("ReadOnlySpan<int> r = s; ref var first = ref MemoryMarshal.GetReference(r); _ = first + 1;")]
    [InlineData("ReadOnlySpan<int> F() => MemoryMarshal.CreateReadOnlySpan(in s[0], 1); _ = F()[0] + F().Length;")]
    [InlineData("ref readonly int F() => ref MemoryMarshal.CreateReadOnlySpan(in s[0], 1)[0]; _ = F() + 1;")]
    [InlineData("ReadOnlySpan<int> r = s; _ = Vector64.LoadUnsafe(in MemoryMarshal.GetReference(r));")]
    [InlineData("var n = 0; foreach (var part in c.Split(s)) { n += part[0]; }")]
    [InlineData("var n = 0; foreach (var (head, count) in new Pairs(s)) { n += head[0] + count; }")]
    [InlineData("ReadOnlySpan<int> r = s; var (head, tail) = r; _ = head[0] + tail.Length;")]
    // The storage belongs to the copied code.
    [InlineData("var t = s; Unsafe.AsRef(in t)[0] = 7; ReadOnlySpan<int> r = t; MemoryMarshal.GetReference(r)++;")]
    [InlineData("Span<int> r = stackalloc int[2]; r[0] = s[0]; MemoryMarshal.GetReference(r) = 7;")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_TheCodeOnlyReadsTheInlineArray(string block)
        => AssertReadAsync("new Trio()", Run(block), "s[0]");

    // Foam does not follow a reference that a method stores in its receiver. Page foam201 names this limit. When Foam
    // reports these writes, move them to the tests above.
    [Theory]
    [InlineData("scoped Holder h = default; h.Set(s); MemoryMarshal.GetReference(h.Items) = 7;")]
    [InlineData("scoped Holder h = default; h.Point(in s[0]); Unsafe.AsRef(in h.One) = 7;")]
    public async Task Generate_Should_AcceptAndLoseTheWrite_When_AHolderGetsTheValueInAnEarlierStatement(string block)
    {
        foreach (var body in Compose("new Trio()", Run(block), "s[0]"))
        {
            // arrange
            var run = CreateTest(body).Run();
            run.AssertValid();

            // act
            var difference = await Assert.ThrowsAsync<EqualException>(() =>
                AuthoredResult.AssertSameAsync<string>(run.Output, "Probe.Caller", 5));

            // assert
            Assert.Contains("Expected: 1 7", difference.Message.Replace("\"", ""));
            Assert.Contains("Actual:   1 0", difference.Message.Replace("\"", ""));
        }
    }

    // The value refers to an object, so the copy writes the same storage.
    [Theory]
    [InlineData("new List<int> { 1 }", "CollectionsMarshal.AsSpan(s)[0] = 7;")]
    [InlineData("new Dictionary<int, int> { [0] = 1 }", "CollectionsMarshal.GetValueRefOrNullRef(s, 0) = 7;")]
    [InlineData("new int[3]", "Unsafe.AsRef(in s)[0] = 7;")]
    [InlineData("new int[3]", "MemoryMarshal.GetReference((ReadOnlySpan<int>)s) = 7;")]
    [InlineData("new int[3]", "Span<int> r = s; MemoryMarshal.Cast<int, short>(r)[0] = 7;")]
    [InlineData("new ArraySegment<int>(new int[3])", "ReadOnlySpan<int> r = s; MemoryMarshal.GetReference(r) = 7;")]
    [InlineData("new string('a', 2)", "MemoryMarshal.GetReference(s.AsSpan()) = 'b';")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_TheReferenceLeadsToAnObject(string source, string block)
        => AssertReadAsync(source, Run(block), "s[0]");

    // The check covers the value before the condition writes it.
    [Theory]
    [InlineData("(Unsafe.AsRef(in t).X = 7) == 7", "FOAM401")]
    [InlineData("(Unsafe.AsRef(in t.X) = 7) == 7", "FOAM401")]
    [InlineData("Unsafe.AsRef(in t).Bump() == 1", "FOAM401")]
    [InlineData("(Uses.Open(in t)[0] = 7) == 7", "FOAM401")]
    [InlineData("Unsafe.AsRef(in t).Peek() == 0", null)]
    [InlineData("Unsafe.AsRef(in t).X == 0", null)]
    [InlineData("Uses.Peek(in t) == 0", null)]
    [InlineData("(CollectionsMarshal.GetValueRefOrNullRef<int, int>(new() { [0] = 1 }, t.X) = 7) == 7", null)]
    public void Generate_Should_RequireTheCheck_When_TheConditionWritesAReferenceToTheValue(
        string condition,
        string? expected)
    {
        foreach (var source in new[] { "Ok(new Cell())", "Steps.Echo(new Cell())" })
        {
            // arrange
            var test = CreateTest(CheckBefore(source, condition));

            // act
            var run = test.Run();

            // assert
            Assert.Equal(expected is null ? [] : [expected], ReadErrors(run));
        }
    }

    // The condition writes an object, not the checked value. Foam cannot know that while the type of 'c' is unknown,
    // and gives no proof when it is not sure.
    [Theory]
    [InlineData("GetCrate(Id)", "FOAM401")]
    [InlineData("Ok(new Crate(1))", null)]
    public void Generate_Should_RequireTheCheck_When_TheConditionWritesTheResultOfAnUnknownCall(
        string receiver,
        string? expected)
    {
        foreach (var source in new[] { "Ok(new Cell())", "Steps.Echo(new Cell())" })
        {
            // arrange
            var test = CreateTest($"{receiver}.Then(c => {CheckBefore(source, "(c.Find(t).A = 7) == 7")})");

            // act
            var run = test.Run();

            // assert
            Assert.Equal(expected is null ? [] : [expected], ReadErrors(run));
        }
    }

    private static string CheckBefore(string source, string condition)
        => $"{source}.Then(s => Check(s).Then(_ => (s is var t && {condition} ? Ok(1) : Ok(0)).Then(x => Save(t))))";

    private static IEnumerable<string> ReadErrors(RunResult run)
        => run
            .GeneratorDiagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(static diagnostic => diagnostic.Id);

    private static string Run(string block) => $"Ok(1).Map(x => {{ {block} return 1; }})";

    // The type of the value is known in the second composition before the factories exist, and unknown in the first.
    private static void AssertWrite(string source, string step, string site)
    {
        foreach (var body in Compose(source, step, "s"))
        {
            // act
            var run = CreateTest(body).Run(true);

            // assert
            var token = TestContext.Current.CancellationToken;
            var error = Assert.Single(
                run.GeneratorDiagnostics,
                static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            var authored = error.Location.SourceTree!;
            Assert.Equal(("FOAM201", site), (error.Id, authored.GetText(token).ToString(error.Location.SourceSpan)));
            Assert.DoesNotContain(
                run.Output.GetDiagnostics(token),
                diagnostic =>
                    diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Location.SourceTree == authored);
        }
    }

    private static async Task AssertReadAsync(string source, string step, string read)
    {
        foreach (var body in Compose(source, step, read))
        {
            var run = CreateTest(body).Run();
            run.AssertValid();
            await AuthoredResult.AssertSameAsync<string>(run.Output, "Probe.Caller", 5);
        }
    }

    private static IEnumerable<string> Compose(string source, string step, string read)
        => new[] { $"Steps.Echo({source})", $"Ok({source})" }
            .Select(value => $"GetCrate(Id).Then(c => {value}.Then(s => {step}.Map(q => $\"{{q}} {{{read}}}\")))");

    private static CompilationTest CreateTest(string body)
    {
        var test = new CompilationTest(Source.Replace("{BODY}", body));
        test.SetOptions(test.Compilation.Options.WithAllowUnsafe(true));
        return test;
    }
}
