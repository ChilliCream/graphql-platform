using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Xunit.Sdk;

namespace Foam.Analyzers.Tests;

/// <summary>
/// C# gives a readable reference to a variable to an <c>in</c> parameter, a <c>ReadOnlySpan&lt;T&gt;</c> or a
/// <c>ref readonly</c> local, and code such as <c>Unsafe.AsRef</c> makes a writable one of it. A copied expression
/// would then write a copy of the value.
/// </summary>
public sealed partial class ReferenceWriteTests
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
        using static Probe.SExtensions;

        namespace Probe;

        [InlineArray(3)]
        public struct Trio { private int _first; }
        public sealed class Box { public int A; }
        public struct Two { public int X; public int Y; public readonly int Sum() => X + Y; }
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
        public interface IKeep { void Keep(scoped ReadOnlySpan<int> items); }
        public interface IPoke { void Poke(in int item); }
        public delegate void Poke(in int item);
        public sealed class Keeper : IPoke
        {
            private unsafe int* _item;
            public void Poke(in int item) => Unsafe.AsRef(in item) = 7;
            public unsafe void Take(in int item) => _item = (int*)Unsafe.AsPointer(ref Unsafe.AsRef(in item));
            public unsafe void Write() => *_item = 7;
        }
        [InterpolatedStringHandler]
        public ref struct Text
        {
            public ReadOnlySpan<int> Last;
            public Text(int literalLength, int formattedCount) => Last = default;
            public void AppendFormatted(ReadOnlySpan<int> items) => Last = items;
            public void AppendFormatted(in int item) => Last = MemoryMarshal.CreateReadOnlySpan(in item, 1);
        }
        public ref struct Holder : IKeep
        {
            public readonly Span<int> Open() => MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(Items), 1);
            public readonly unsafe int* Address() => (int*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(Items));
            public ReadOnlySpan<int> Items;
            public ref readonly int One;
            public int this[ReadOnlySpan<int> items] { get { Items = items; return items.Length; } }
            public void Set(ReadOnlySpan<int> items) => Items = items;
            public void Point([UnscopedRef] in int item) => One = ref item;
            public void Keep(scoped ReadOnlySpan<int> items)
                => Items = MemoryMarshal.CreateReadOnlySpan(in MemoryMarshal.GetReference(items), items.Length);
            public readonly void Write() => MemoryMarshal.GetReference(Items) = 7;
            public readonly bool Same(scoped ReadOnlySpan<int> items) => Items.SequenceEqual(items);
            public readonly ref readonly int GetPinnableReference() => ref MemoryMarshal.GetReference(Items);
        }
        public delegate void Change(ref Holder holder);
        // Copies the items to a buffer of its own, and keeps the last ones that it gets.
        public ref struct Builder
        {
            private readonly Span<int> _buffer;
            private int _count;
            public Builder(Span<int> buffer) => _buffer = buffer;
            public ReadOnlySpan<int> Last { get; private set; }
            public readonly ReadOnlySpan<int> Written => _buffer[.._count];
            public readonly Span<int> Buffer => _buffer;
            public readonly ref int this[int index] => ref _buffer[index];
            public void Append(scoped ReadOnlySpan<int> items)
            {
                items.CopyTo(_buffer[_count..]);
                _count += items.Length;
                Last = MemoryMarshal.CreateReadOnlySpan(in MemoryMarshal.GetReference(items), items.Length);
            }
            [UnscopedRef] public ref Builder Add(scoped ReadOnlySpan<int> items) { Append(items); return ref this; }
            public readonly bool TryRead(out ReadOnlySpan<int> last) { last = Last; return true; }
            public readonly bool TryOpen(out Span<int> buffer) { buffer = _buffer; return true; }
            public readonly ref int GetPinnableReference() => ref MemoryMarshal.GetReference(_buffer);
            public readonly int Sum() { var n = 0; foreach (var item in Written) { n += item; } return n; }
        }
        // Copies the items to a buffer of its own and returns itself by value.
        public ref struct Chain
        {
            private readonly Span<int> _buffer;
            public Chain(Span<int> buffer) => _buffer = buffer;
            public int Count { get; private set; }
            public Chain Add(scoped ReadOnlySpan<int> items)
            {
                items.CopyTo(_buffer[Count..]);
                Count += items.Length;
                return this;
            }
        }
        public sealed class Table
        {
            private readonly int[] _slots = new int[3];
            public ref int this[in Cell key] => ref Unsafe.AsRef(in key.X);
            public ref int this[int key] => ref _slots[key];
            public ref Holder Pick(ref Holder holder) => ref holder;
        }
        public sealed record Crate(int Size)
        {
            private readonly Box _box = new();
            public Span<int> Open(in Cell cell) => new(ref Unsafe.AsRef(in cell.X));
            public Box Find(Cell cell) => _box;
            public string Text(Cell cell) => "t" + cell.X;
            public unsafe int* Address(in Cell cell) => (int*)Unsafe.AsPointer(ref Unsafe.AsRef(in cell.X));
            public Parts Split(ReadOnlySpan<int> items) => new(items);
            public int Count(Cell cell) => cell.X;
            public ReadOnlySpan<int> Items(in Cell cell) => new(in cell.X);
            public ReadOnlySpan<int> Scan(scoped in Cell cell) => MemoryMarshal.CreateReadOnlySpan(in cell.X, 1);
            public unsafe void* Raw(in Cell cell) => Unsafe.AsPointer(ref Unsafe.AsRef(in cell.X));
            public unsafe int* First(in Two two) => (int*)Unsafe.AsPointer(ref Unsafe.AsRef(in two.X));
            public Holder Hold() => default;
            public Text Format(Text text) => text;
            public Builder Build() => new(new int[9]);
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
            public static void Load(this ref Holder holder, ReadOnlySpan<int> items) => holder.Items = items;
            public static void AddMark(ref Builder builder) => builder.Append([9]);
            public static void Poke(in int item) => Unsafe.AsRef(in item) = 7;
            public static void PokeAll(ReadOnlySpan<int> items) => MemoryMarshal.GetReference(items) = 7;
        }

        public sealed class Writable;
        public static partial class S
        {
            [Step] public partial record GetCrate(int Id) { private Crate Execute() => new(Id); }
            [Step] public partial record Echo<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Show(object? Value) { private string Execute() => "" + Value; }
        }
        public sealed record AccessDenied;
        public static partial class S
        {
            [Step] public sealed partial record Check([Ensures<Writable>] Cell Cell)
            {
                private static bool IsWritable([Proves<Writable>] Cell cell) => true;
                private IStep<Unit> Execute() => IsWritable(Cell) ? Ok() : Error(new AccessDenied());
            }
            [Step] public partial record Save([Requires<Writable>] Cell Cell) { private string Execute() => "" + Cell.X; }
        }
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

    // The type of 'c' is not known before the factories exist.
    [Theory]
    [InlineData("unsafe { var p = 0 + c.Address(in s); *p = 7; }")]
    [InlineData("unsafe { var p = (int*)c.Raw(in s); *p = 7; }")]
    [InlineData("unsafe { int* F() => c.Address(in s); *F() = 7; }")]
    [InlineData("unsafe { var n = (nint)c.Address(in s); *(int*)n = 7; }")]
    [InlineData("unsafe { Unsafe.AsRef<int>((int*)c.Raw(in s)) = 7; }")]
    [InlineData("unsafe { var p = Uses.Address(in s) + 0; *p = 7; }")]
    [InlineData("var r = (ReadOnlySpan<int>)c.Items(in s); MemoryMarshal.GetReference(r) = 7;")]
    [InlineData("if (c.Items(in s) is var r) { MemoryMarshal.GetReference(r) = 7; }")]
    [InlineData("_ = c.Items(in s) is var r; MemoryMarshal.GetReference(r) = 7;")]
    [InlineData("_ = c.Items(in s) switch { var r => MemoryMarshal.GetReference(r) = 7 };")]
    [InlineData("switch (c.Items(in s)) { case var r: MemoryMarshal.GetReference(r) = 7; break; }")]
    [InlineData("ReadOnlySpan<int> F() { return c.Scan(in s); } MemoryMarshal.GetReference(F()) = 7;")]
    public void Generate_Should_ReportTheWrite_When_TheResultOfAnUnknownCallIsPassedOn(string block)
        => AssertWrite(Cell, Run(block), "s");

    [Fact]
    public void Generate_Should_ReportTheWrite_When_AnUnknownCallGivesAPointerThatMoves()
        => AssertWrite("new Two()", Run("unsafe { var p = c.First(in s) + 1; *p = 7; }"), "s");

    [Theory]
    [InlineData("static void F(in Cell i) => Unsafe.AsRef(in i.X) = 7; F(in s);")]
    [InlineData("void F(ref readonly Cell i) { ref readonly var r = ref i.X; Unsafe.AsRef(in r) = 7; } F(in s);")]
    [InlineData("static void F<T>(in T i) => Unsafe.AsRef(in i) = default!; F<Cell>(in s);")]
    [InlineData("static void G(in int i) => Unsafe.AsRef(in i) = 7; static void F(in Cell i) => G(in i.X); F(in s);")]
    [InlineData("void F(in Cell i) => c.Open(in i)[0] = 7; F(in s);")]
    [InlineData("unsafe { static void F(int* p) => *p = 7; F(c.Address(in s)); }")]
    [InlineData("unsafe { static void F(int* p, out int* o) => o = p; F(c.Address(in s), out var t); *t = 7; }")]
    public void Generate_Should_ReportTheWrite_When_ALocalFunctionWritesTheStructThatItGets(string block)
        => AssertWrite(Cell, Run(block), "s");

    [Theory]
    [InlineData("void F(ReadOnlySpan<int> r) => MemoryMarshal.GetReference(r) = 7; F(s);")]
    [InlineData("void F(int n, ReadOnlySpan<int> r) => MemoryMarshal.GetReference(r) = n; F(r: s, n: 7);")]
    [InlineData("void F(in ReadOnlySpan<int> r) => Unsafe.AsRef(in r[0]) = 7; ReadOnlySpan<int> t = s; F(in t);")]
    [InlineData(
        "void F(ReadOnlySpan<int> r) { if (r.Length > 1) { F(r[1..]); } else { MemoryMarshal.GetReference(r) = 7; } }"
            + " F(s);")]
    [InlineData(
        "void F(ReadOnlySpan<int> r, out ReadOnlySpan<int> o) { o = r; Unsafe.AsRef(in o[0]) = 7; } F(s, out _);")]
    public void Generate_Should_ReportTheWrite_When_ALocalFunctionWritesTheSpanThatItGets(string block)
        => AssertWrite("new Trio()", Run(block), "s");

    // The local function reads 's' itself, so each of its calls can get the reference.
    [Theory]
    [InlineData(
        "void F(out ReadOnlySpan<int> r) => r = MemoryMarshal.CreateReadOnlySpan(in s[0], 1);"
            + " F(out var t); MemoryMarshal.GetReference(t) = 7;")]
    [InlineData(
        "ReadOnlySpan<int> F(ReadOnlySpan<int> r) => r.IsEmpty ? F(MemoryMarshal.CreateReadOnlySpan(in s[0], 1)) : r;"
            + " MemoryMarshal.GetReference(F(default)) = 7;")]
    [InlineData(
        "ReadOnlySpan<int> F(ReadOnlySpan<int> r) { var t = MemoryMarshal.CreateReadOnlySpan(in s[0], 1);"
            + " if (r.IsEmpty) { _ = F(t).Length; return t; } return r; }"
            + " MemoryMarshal.GetReference(F(default)) = 7;")]
    [InlineData(
        "ReadOnlySpan<T> F<T>() where T : struct"
            + " => MemoryMarshal.Cast<int, T>(MemoryMarshal.CreateReadOnlySpan(in s[0], 1));"
            + " MemoryMarshal.GetReference(F<int>()) = 7;")]
    public void Generate_Should_ReportTheWrite_When_ALocalFunctionGivesAReferenceToItsCalls(string block)
        => AssertWrite("new Trio()", Run(block), "s[0]");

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
    [InlineData("h.Set(s); MemoryMarshal.GetReference(h.Items) = 7;", "s")]
    [InlineData("h.Point(in s[0]); Unsafe.AsRef(in h.One) = 7;", "s[0]")]
    [InlineData("h.Load(s); Unsafe.AsRef(in h.Items[0]) = 7;", "s")]
    [InlineData("h.Set(s); var t = h; MemoryMarshal.GetReference(t.Items) = 7;", "s")]
    [InlineData("h.Set(s); ref var t = ref h; MemoryMarshal.GetReference(t.Items) = 7;", "s")]
    [InlineData("ref var t = ref h; t.Keep(s); MemoryMarshal.GetReference(h.Items) = 7;", "s")]
    // The result can refer to another variable than the one that the method runs on.
    [InlineData("ReadOnlySpan<int> r = s; new Table().Pick(ref h).Items = r; Unsafe.AsRef(in h.Items[0]) = 7;", "s")]
    [InlineData("h.Set(s); if (h is var t) { MemoryMarshal.GetReference(t.Items) = 7; }", "s")]
    [InlineData("h.Set(s); unsafe { fixed (int* p = h) { *p = 7; } }", "s")]
    [InlineData("scoped var t = c.Hold(); t.Set(s); MemoryMarshal.GetReference(t.Items) = 7;", "s")]
    [InlineData("void F(ref Holder i) => i.Keep(s); F(ref h); MemoryMarshal.GetReference(h.Items) = 7;", "s")]
    [InlineData(
        "void F(ref Holder i, ReadOnlySpan<int> r) => i.Set(r); F(ref h, s); MemoryMarshal.GetReference(h.Items) = 7;",
        "s")]
    [InlineData("Change f = (ref Holder i) => { i.Keep(s); MemoryMarshal.GetReference(i.Items) = 7; }; f(ref h);", "s")]
    [InlineData(
        "scoped Holder g = default; (x > 0 ? ref h : ref g).Set(s); MemoryMarshal.GetReference(h.Items) = 7;",
        "s")]
    [InlineData(
        "scoped Holder g = default; ref var t = ref (x > 0 ? ref h : ref g); t.Keep(s);"
            + " MemoryMarshal.GetReference(h.Items) = 7;",
        "s")]
    [InlineData(
        "scoped Holder g = default; ref var t = ref g; t = ref h; t.Keep(s);"
            + " MemoryMarshal.GetReference(h.Items) = 7;",
        "s")]
    [InlineData(
        "void F<T>(T n, ref Holder i) => i.Keep(s); F(1, ref h); MemoryMarshal.GetReference(h.Items) = 7;",
        "s")]
    [InlineData(
        "void F<T>(ref T i) where T : IKeep, allows ref struct => i.Keep(MemoryMarshal.CreateReadOnlySpan(in s[0], 1));"
            + " F(ref h); MemoryMarshal.GetReference(h.Items) = 7;",
        "s[0]")]
    [InlineData(
        "void F<T>(ref T i) where T : IKeep, allows ref struct => i.Keep(s); F(ref h);"
            + " MemoryMarshal.GetReference(h.Items) = 7;",
        "s")]
    [InlineData(
        "T F<T>(T i) where T : IKeep, allows ref struct"
            + " { i.Keep(MemoryMarshal.CreateReadOnlySpan(in s[0], 1)); return i; }"
            + " MemoryMarshal.GetReference(F(h).Items) = 7;",
        "s[0]")]
    [InlineData("scoped Text t = $\"{(ReadOnlySpan<int>)s}\"; MemoryMarshal.GetReference(t.Last) = 7;", "s")]
    public void Generate_Should_ReportTheWrite_When_AHolderGetsTheValueInAnEarlierStatement(string block, string site)
        => AssertWrite("new Trio()", Run("scoped Holder h = default; " + block), site);

    [Theory]
    [InlineData("b.Append(s); MemoryMarshal.GetReference(b.Last) = 7;")]
    [InlineData("b.Append(s); b.TryRead(out var r); MemoryMarshal.GetReference(r) = 7;")]
    [InlineData("b.Append(s); var t = b; MemoryMarshal.GetReference(t.Last) = 7;")]
    [InlineData("b.Add(new int[1]).Add(s); MemoryMarshal.GetReference(b.Last) = 7;")]
    // Foam cannot tell that the result refers to the buffer.
    [InlineData("b.Append(s); MemoryMarshal.GetReference(b.Written) = 7;")]
    // Foam does not order the calls of a ref struct.
    [InlineData("scoped Holder h = default; h.Set(new int[3]); MemoryMarshal.GetReference(h.Items) = 7; h.Set(s);")]
    public void Generate_Should_ReportTheWrite_When_TheReadableResultOfABuilderIsWritten(string block)
        => AssertWrite("new Trio()", Run("var b = new Builder(new int[9]); " + block), "s");

    // The methods only read, but have the declaration of one whose result writes the value. Page foam201 names the copy
    // as a way out.
    [Theory]
    [InlineData("var b = new Chain(new int[9]); _ = b.Add({0}).Add({0}).Count;")]
    [InlineData("var b = new Chain(new int[9]); b = b.Add({0}); _ = b.Count;")]
    [InlineData("var b = new Builder(new int[9]); b.Add({0}).Add({0}); _ = b.Sum();")]
    [InlineData("var b = new Builder(new int[9]); b.Add({0}); _ = b.Sum();")]
    public async Task Generate_Should_AcceptOnlyACopy_When_ABuilderReturnsItself(string block)
    {
        AssertWrite("new Trio()", Run(string.Format(block, "s")), "s");
        await AssertReadAsync("new Trio()", Run("var t = s; " + string.Format(block, "t")), "s[0]");
    }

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
    [InlineData("({0} ? Show(1) : Show(2))")]
    [InlineData("Show({0})")]
    public void Generate_Should_ReportTheWrite_When_APatternTakesTheSpanOfAnUnknownCall(string step)
        => AssertWrite(
            Cell,
            string.Format(step, "c.Items(in s) is var r && (MemoryMarshal.GetReference(r) = 7) == 7"),
            "s");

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
    [InlineData("var n = c.Count(s) + 1; _ = n;")]
    [InlineData("_ = (long)c.Count(s);")]
    [InlineData("if (c.Text(s) is var t) { _ = t.Length; }")]
    [InlineData("if (c.Items(in s) is var r) { _ = r[0] + r.Length; }")]
    [InlineData("_ = c.Count(s) switch { 1 => 2, var i => i };")]
    [InlineData("string F() => c.Text(s); _ = F().Length;")]
    [InlineData("ReadOnlySpan<int> F() => c.Scan(in s); _ = F()[0] + F().Length;")]
    [InlineData("unsafe { var p = c.Address(in s) + 0; _ = *p + p[0]; }")]
    [InlineData("unsafe { var p = (int*)c.Raw(in s); _ = *p; }")]
    [InlineData("unsafe { int* F() => c.Address(in s); _ = *F(); }")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_TheCodeOnlyReadsTheResultOfAnUnknownCall(string block)
        => AssertReadAsync(Cell, Run(block), "s.X");

    [Fact]
    public Task Generate_Should_GiveTheValueOfCSharp_When_AReadOnlyMethodRunsThroughAPointer()
        => AssertReadAsync("new Two()", Run("unsafe { var p = (Two*)c.First(in s); _ = p->Sum() + p->Y; }"), "s.X");

    [Theory]
    [InlineData("({0} ? Show(1) : Show(2))")]
    [InlineData("Show({0})")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_APatternOnlyReadsTheSpanOfAnUnknownCall(string step)
        => AssertReadAsync(
            Cell,
            string.Format(step, "c.Items(in s) is var r && c.Text(s) is var t && r[0] + t.Length == 2"),
            "s.X");

    [Theory]
    [InlineData("int F(in Cell i) => i.X + i.Peek(); _ = F(in s);")]
    [InlineData("static int F<T>(in T i) => i!.GetHashCode() * 0; _ = F(in s);")]
    [InlineData("string F(in Cell i) => c.Text(i) + (c.Count(i) + 1); _ = F(in s);")]
    [InlineData("unsafe { static int F(int* p) => *p; _ = F(c.Address(in s)); }")]
    // The write changes a variable of the copied code.
    [InlineData(
        "ref readonly int F(in Cell i) => ref i.X; var t = new Cell(); Unsafe.AsRef(in F(in t)) = 7; _ = F(in s);")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_ALocalFunctionOnlyReadsTheStructThatItGets(string block)
        => AssertReadAsync(Cell, Run(block), "s.X");

    [Theory]
    [InlineData("int F(ReadOnlySpan<int> r) => r.IsEmpty ? 0 : r[0] + F(r[1..]); _ = F(s);")]
    [InlineData("int F(scoped ReadOnlySpan<int> r) { while (r.Length > 1) { r = r[1..]; } return r[0]; } _ = F(s);")]
    [InlineData(
        "void F(out ReadOnlySpan<int> r) => r = MemoryMarshal.CreateReadOnlySpan(in s[0], 1); F(out var t); _ = t[0];")]
    // The writes change arrays of the copied code.
    [InlineData(
        "void F(ref ReadOnlySpan<int> r) => r = r[1..]; ReadOnlySpan<int> t = s; F(ref t); _ = t[0];"
            + " ReadOnlySpan<int> o = new int[2]; F(ref o); MemoryMarshal.GetReference(o) = 7;")]
    [InlineData(
        "void F(ReadOnlySpan<int> r, out ReadOnlySpan<int> o) => o = r[..1]; F(s, out var t); _ = t[0];"
            + " ReadOnlySpan<int> u = new int[2]; F(u, out var v); MemoryMarshal.GetReference(v) = 7;")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_ALocalFunctionOnlyReadsTheSpanThatItGets(string block)
        => AssertReadAsync("new Trio()", Run(block), "s[0]");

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

    // What the builder can write is its own buffer.
    [Theory]
    [InlineData("b.Append(s); _ = b.Sum() + b.Last[0] + b.Written.Length;")]
    [InlineData("b.Append(s); b.Buffer[0] = 7; b[1]++; b.Append(s); _ = b.Sum();")]
    [InlineData("b.Append(s); if (b.TryOpen(out var t)) { t.Fill(7); } _ = b.Sum();")]
    [InlineData("b.Append(s); Uses.AddMark(ref b); _ = b.Sum();")]
    [InlineData("b.Add(new int[1]).Append(s); b.Buffer[0] = 7; _ = b.Sum();")]
    // Page foam201 names separate statements as a way out for a builder that returns itself by value.
    [InlineData("var t = new Chain(new int[9]); t.Add(s); t.Add(s); _ = t.Count;")]
    [InlineData("b.Append(s); var t = b; t[0] = 7; ref var u = ref t; u[1] = 7; _ = u.Sum();")]
    [InlineData("b.Append(s); unsafe { fixed (int* p = b) { *p = 7; } } _ = b.Sum();")]
    [InlineData("scoped var t = c.Build(); t.Append(s); t.Buffer[0] = 7; _ = t.Sum();")]
    [InlineData("void F(ref Builder i) { i.Append(s); i.Append(s); } F(ref b); b[0] = 7; _ = b.Sum();")]
    [InlineData("scoped Holder h = default; h.Set(s); _ = h.Items[0] + h.Items.Length;")]
    // A readonly method cannot store the value.
    [InlineData(
        "scoped Holder h = default; h.Set(new int[3]); _ = h.Same(s); MemoryMarshal.GetReference(h.Items) = 7;")]
    [InlineData("scoped Holder h = default; h.Point(in s[1]); var t = x > 0 ? h : default; _ = t.One + h.One;")]
    [InlineData("scoped Holder h = default; h.Set(s); unsafe { fixed (int* p = h) { _ = *p + p[1]; } }")]
    [InlineData("Holder h = default; void F(ref Holder i) => i.Keep(s); Change f = F; f(ref h); _ = h.Items[0];")]
    [InlineData(
        "void F<T>(ref T i) where T : IKeep, allows ref struct => i.Keep(MemoryMarshal.CreateReadOnlySpan(in s[0], 1));"
            + " scoped Holder h = default; F(ref h); _ = h.Items[0] + h.Items.Length;")]
    [InlineData(
        "void F<T>(ref T i) where T : IKeep, allows ref struct => i.Keep(s);"
            + " scoped Holder h = default; F(ref h); _ = h.Items[0];")]
    public Task Generate_Should_GiveTheValueOfCSharp_When_ABuilderOrAHolderOnlyReadsTheValue(string block)
        => AssertReadAsync("new Trio()", Run("var b = new Builder(new int[9]); " + block), "s[0]");

    // Foam reads the declaration of a method outside the block, not its body, and does not know which code a delegate
    // runs, also when it is a lambda in the block. Page foam201 names this limit and the ones below.
    [Theory]
    [InlineData("Uses.Poke(in s[0]);")]
    [InlineData("Uses.PokeAll(s);")]
    [InlineData("IPoke p = new Keeper(); p.Poke(in s[0]);")]
    [InlineData("Poke f = Uses.Poke; f(in s[0]);")]
    [InlineData("Poke f = (in int i) => Unsafe.AsRef(in i) = 7; f(in s[0]);")]
    public Task Generate_Should_AcceptAndLoseTheWrite_When_AMethodOrADelegateWritesInItsOwnBody(string block)
        => AssertLostWriteAsync(block);

    // The body of the holder is outside the block too. A raw pointer does not follow a value that the garbage collector
    // moves, so these rows pin it.
    [Theory]
    [InlineData("scoped Holder h = default; h.Set(s); h.Write();")]
    [InlineData("scoped Holder h = default; h.Set(s); h.Open()[0] = 7;")]
    [InlineData("scoped Holder h = default; h.Set(s); unsafe { fixed (int* p = h) { *h.Address() = 7; } }")]
    [InlineData(
        "scoped Holder h = default; h.Set(s); var k = new Keeper();"
            + " unsafe { fixed (int* p = h) { k.Take(in s[0]); k.Write(); } }")]
    public Task Generate_Should_AcceptAndLoseTheWrite_When_AHolderWritesInItsOwnBody(string block)
        => AssertLostWriteAsync(block);

    // Foam does not know which variable the caller of a delegate passes, or which one a method returns by ref.
    [Theory]
    [InlineData("Change f = (ref Holder i) => i.Keep(s); f(ref h); MemoryMarshal.GetReference(h.Items) = 7;")]
    [InlineData("new Table().Pick(ref h).Keep(s); MemoryMarshal.GetReference(h.Items) = 7;")]
    public Task Generate_Should_AcceptAndLoseTheWrite_When_AHolderGetsTheValueThroughAnUnknownRef(string block)
        => AssertLostWriteAsync("scoped Holder h = default; " + block);

    // Foam takes a getter for code that only reads.
    [Fact]
    public Task Generate_Should_AcceptAndLoseTheWrite_When_AnIndexerStoresTheValue()
        => AssertLostWriteAsync(
            "scoped Holder h = default; _ = h[(ReadOnlySpan<int>)s]; MemoryMarshal.GetReference(h.Items) = 7;");

    // Foam follows only a span that a string handler takes, and only when the type of the handler is known.
    [Theory]
    [InlineData("scoped Text t = $\"{s[0]}\"; MemoryMarshal.GetReference(t.Last) = 7;")]
    [InlineData("scoped var t = c.Format($\"{(ReadOnlySpan<int>)s}\"); MemoryMarshal.GetReference(t.Last) = 7;")]
    public Task Generate_Should_AcceptAndLoseTheWrite_When_AStringHandlerKeepsTheValue(string block)
        => AssertLostWriteAsync(block);

    private static async Task AssertLostWriteAsync(string block)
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

        // The page names a copy as the way out.
        var copied = "var copy = s; " + ValueName().Replace(block, "copy");
        await AssertReadAsync("new Trio()", Run(copied), "s[0]");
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
        foreach (var source in new[] { "Ok(new Cell())", "S.Echo(new Cell())" })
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
        foreach (var source in new[] { "Ok(new Cell())", "S.Echo(new Cell())" })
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
        => new[] { $"S.Echo({source})", $"Ok({source})" }.Select(value =>
            $"GetCrate(Id).Then(c => {value}.Then(s => {step}.Map(q => $\"{{q}} {{{read}}}\")))"
        );

    private static CompilationTest CreateTest(string body)
    {
        var test = new CompilationTest(Source.Replace("{BODY}", body));
        test.SetOptions(test.Compilation.Options.WithAllowUnsafe(true));
        return test;
    }

    [GeneratedRegex(@"\bs\b")]
    private static partial Regex ValueName();
}
