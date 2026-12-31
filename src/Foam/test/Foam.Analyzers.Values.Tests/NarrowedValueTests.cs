using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A pattern, a condition or a switch arm can prove that the value of an earlier step is not null. The generated code
/// has the types of plain C# there, and only the warnings that plain C# gives. Each body runs with the id 5, and with
/// the id -5, for which the steps find nothing.
/// </summary>
public sealed class NarrowedValueTests
{
    private const string Library = """
        using System.Collections.Immutable;
        using Foam;
        using static Foam.Flow;
        namespace Lib;
        public enum Color { Red, Blue }
        public readonly record struct Point(int X);
        public readonly record struct Area(int Width, int Height);
        public sealed record Entry(int Id, string Name, string? Note, int? Size);
        public sealed record Busy;
        public sealed record Late(string? Note, int Code);
        public sealed record Missing(string Name);
        public static partial class S
        {
            [Step] public partial record Delay(int Id) { private Result<int> Execute() => Id > 7 ? Error(new Busy()) : Error(new Late(Id > 0 ? "late" : null, Id)); }
        }
        public readonly record struct Tag(int Id, string? Note);
        public static partial class S
        {
            [Step] public partial record FindTag(int Id) { private Tag? Execute() => Id > 0 ? new Tag(Id, "tag") : null; }
            [Step] public partial record GetTag(int Id) { private Tag Execute() => new(Id, Id > 0 ? "tag" : null); }
            [Step] public partial record FindPair(int Id) { private (string? A, int? B)? Execute() => Id > 0 ? ("a", Id) : null; }
            [Step] public partial record FindName(int Id) { private string? Execute() => Id > 0 ? "n" + Id : null; }
            [Step] public partial record GetName(int Id) { private string Execute() => "g" + Id; }
            [Step] public partial record FindNumber(int Id) { private int? Execute() => Id > 0 ? Id : null; }
            [Step] public partial record FindEntry(int Id) { private Entry? Execute() => Id > 0 ? new(Id, "e" + Id, "note", Id) : null; }
            [Step] public partial record GetEntry(int Id) { private Entry Execute() => new(Id, "e" + Id, null, Id > 0 ? Id : null); }
            [Step] public partial record FindPoint(int Id) { private Point? Execute() => Id > 0 ? new Point(Id) : null; }
            [Step] public partial record FindArea(int Id) { private Area? Execute() => Id > 0 ? new Area(Id, 2) : null; }
            [Step] public partial record FindColor(int Id) { private Color? Execute() => Id > 0 ? Color.Blue : null; }
            [Step] public partial record FindBlock(int Id) { private ImmutableArray<int>? Execute() => Id > 0 ? [Id, 2] : null; }
            [Step] public partial record FindSame<T>(T Value, int Id) where T : class { private T? Execute() => Id > 0 ? Value : null; }
            [Step] public partial record Fail(int Id) { private Result<int> Execute() => Id == 0 ? Ok(1) : Error(new Busy()); }
            [Step] public partial record Count(int Id) { private int Execute() => Id; }
            [Step] public partial record Show(string Text) { private string Execute() => Text; }
            [Step] public partial record Within<T>(IStep<T> Child) { private IStep<T> Execute() => Child.Map(v => v); }
            [Step] public partial record Lead<T>(T Value, IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => n is null ? Value : n); }
            [Step] public partial record Trail<T>(IStep<T> Next, T Value) { private IStep<T> Execute() => Next.Map(n => n is null ? Value : n); }
            [Step] public partial record Titled(string Title, IStep<int> Next) { private IStep<int> Execute() => Next.Map(n => n + Title.Length); }
            [Step] public partial record Named<T>(string Title, IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => n); }
            [Step] public partial record Sized(int Size, IStep<int> Next) { private IStep<int> Execute() => Next.Map(n => n + Size); }
        }
        public static class Data
        {
            // The overload shows the static type. A reference that may be null gives a warning.
            public static string Kind(string value) => "string " + value;
            public static string Kind(int value) => "int " + value;
            public static string Kind(int? value) => "int? " + value;
            public static string Kind(Point value) => "Point " + value;
            public static string Kind(Point? value) => "Point? " + value;
            public static string Kind(Area value) => "Area " + value;
            public static string Kind(Area? value) => "Area? " + value;
            public static string Kind(Color value) => "Color " + value;
            public static string Kind(Color? value) => "Color? " + value;
            public static string Kind(ImmutableArray<int> value) => "block " + value.Length;
            public static string Kind(ImmutableArray<int>? value) => "block? " + value?.Length;
            public static string Kind(Entry value) => "Entry " + value.Name;
            public static string Kind((string? A, int? B) value) => "pair " + value;
            public static string Kind((string? A, int? B)? value) => "pair? " + value;
            public const string? None = null;
            public static object? Box(object? value) => value;
            public static bool Find(string? text, out string found) { found = text ?? "none"; return text is not null; }
        }
        """;

    private static readonly Lazy<byte[]> s_library = new(static () =>
    {
        var run = new CompilationTest(Library, "Shared").Run();
        run.AssertValid();
        using var image = new MemoryStream();
        Assert.True(run.Output.Emit(image).Success);
        return image.ToArray();
    });

    [Theory]
    [InlineData("FindName(Id).Then(n => n is { } s ? Ok(s) : Ok(\"b\"))")]
    [InlineData("FindNumber(Id).Then(n => n is { } s ? Ok(s) : Ok(1))")]
    [InlineData("FindEntry(Id).Then(n => n is { } s ? Ok(s) : Error(new Busy()))")]
    [InlineData("FindPoint(Id).Then(n => n is { } s ? Ok(s) : Ok(new Point(1)))")]
    [InlineData("FindColor(Id).Then(n => n is { } s ? Ok(s) : Ok(Color.Red))")]
    [InlineData("FindNumber(Id).Then(n => n is int s ? Ok(s) : Ok(1))")]
    [InlineData("FindName(Id).Then(n => n is string s ? Ok(s) : Ok(\"b\"))")]
    [InlineData("FindNumber(Id).Then(n => n is var s && s > 0 ? Ok(s) : Ok(n))")]
    [InlineData("FindName(Id).Then(n => n is var s && s != null ? Ok(s) : Ok(\"b\"))")]
    [InlineData("FindNumber(Id).Then(n => n is { } and var s ? Ok(s) : Ok(1))")]
    [InlineData("FindName(Id).Then(n => n is not null and var s ? Ok(s) : Ok(\"b\"))")]
    [InlineData("FindNumber(Id).Then(n => (n) is ({ } s) ? Ok(s) : Ok(1))")]
    [InlineData("FindNumber(Id).Then(n => n is not { } s ? Ok(1) : Ok(s))")]
    [InlineData("FindEntry(Id).Then(n => n is { Size: { } z, Note: { } t } f ? Ok(z + t.Length + f.Id) : Ok(1))")]
    [InlineData("GetEntry(Id).Then(n => n.Size is { } s ? Ok(s) : Ok(1))")]
    [InlineData("FindNumber(Id).Then(n => FindName(Id).Then(m => n is { } s && m is { } t ? Ok(s + t) : Ok(\"b\")))")]
    [InlineData("FindNumber(Id).Then(n => n is { } s ? Count(s) : Count(1))")]
    [InlineData("FindNumber(Id).Then(n => n is { } s ? Count(1).Map(c => s) : Ok(1))")]
    [InlineData("Within(FindNumber(Id).Then(n => n is { } s ? Ok(s) : Ok(1)))")]
    [InlineData("Within(FindName(Id).Then(n => n is { } s ? Ok(s) : Ok(\"b\")))")]
    [InlineData("FindNumber(Id).Then(n => n is { } s ? Within(Ok(s)) : Within(Ok(1)))")]
    [InlineData("FindName(Id).Then(n => n is { } s ? Within(Ok(s)) : Within(Ok(\"b\")))")]
    [InlineData("FindNumber(Id).Then(n => n is { } s ? Sized(s, Ok(s)) : Sized(1, Ok(1)))")]
    [InlineData("FindNumber(Id).Then(n => n switch { { } s => Ok(s), _ => Ok(1) })")]
    [InlineData("FindName(Id).Then(n => n switch { { } s => Ok(s), _ => Ok(\"b\") })")]
    [InlineData("FindNumber(Id).Then(n => n switch { { } s when s > 1 => Ok(s), _ => Ok(1) })")]
    [InlineData("FindNumber(Id).Then(n => Id switch { 5 when n is { } s => Ok(s), _ => Ok(1) })")]
    [InlineData("from n in FindNumber(Id) let m = n from s in (m is { } v ? Ok(v) : Ok(1)) select s")]
    [InlineData(
        "from n in FindName(Id) from s in (n is { } v ? Ok(v) : Ok(\"b\")) from t in Named(s, Count(1)) select s")]
    [InlineData("FindBlock(Id).Then(l => l is [_, ..] v ? Ok(v) : Ok(ImmutableArray.Create(1)))")]
    [InlineData("FindBlock(Id).Then(l => l is [_, ..] and var v ? Ok(v) : Ok(ImmutableArray.Create(1)))")]
    [InlineData("FindBlock(Id).Then(l => l switch { [_, ..] v => Ok(v), _ => Ok(ImmutableArray.Create(1)) })")]
    [InlineData("FindName(Id).Then(n => n is ['n', ..] s ? Ok(s) : Ok(\"b\"))")]
    [InlineData("FindNumber(Id).Then(n => n is > 1 and var s ? Ok(s) : Ok(1))")]
    [InlineData("FindNumber(Id).Then(n => n is 5 and var s ? Ok(s) : Ok(1))")]
    [InlineData("FindColor(Id).Then(n => n is Color.Blue and var s ? Ok(s) : Ok(Color.Red))")]
    [InlineData("FindName(Id).Then(n => n is \"n5\" and var s ? Ok(s) : Ok(\"b\"))")]
    [InlineData("FindNumber(Id).Then(n => n is int and var s ? Ok(s) : Ok(1))")]
    [InlineData("FindNumber(Id).Then(n => n is int t and var s ? Ok(s + t) : Ok(1))")]
    [InlineData("FindArea(Id).Then(n => n is Area { } and var s ? Ok(s) : Ok(new Area(1, 1)))")]
    [InlineData("FindArea(Id).Then(n => n is (_, 2) s ? Ok(s) : Ok(new Area(1, 1)))")]
    [InlineData("FindArea(Id).Then(n => n is (_, 2) and var s ? Ok(s) : Ok(new Area(1, 1)))")]
    [InlineData("FindArea(Id).Then(n => n is var (w, h) and var s ? Ok(s) : Ok(new Area(1, 1)))")]
    [InlineData("FindNumber(Id).Then(n => (n, Id) is ({ } s, _) ? Ok(s) : Ok(1))")]
    [InlineData("FindNumber(Id).Then(n => n is not ({ } and var s) ? Ok(1) : Ok(s))")]
    [InlineData("FindNumber(Id).Then(n => n is ({ } and var t) and var s ? Ok(s + t) : Ok(1))")]
    [InlineData("FindNumber(Id).Then(n => n is (var t and { }) and var s ? Ok(s) : Ok(1))")]
    [InlineData("FindNumber(Id).Then(n => n is ({ } or > 1) and var s ? Ok(s) : Ok(1))")]
    [InlineData("FindNumber(Id).Then(n => n is (5 or { }) and var s ? Ok(s) : Ok(1))")]
    [InlineData("FindNumber(Id).Then(n => n is (int or { }) and var s ? Ok(s) : Ok(1))")]
    [InlineData("FindBlock(Id).Then(l => l is ([_] or [_, _]) and var v ? Ok(v) : Ok(ImmutableArray.Create(1)))")]
    public async Task Generate_Should_UseTheTypeOfTheVariable_When_APatternExcludesNull(string source)
        => await AssertSameAsync($"({source}).Map(y => Data.Kind(y))");

    // C# keeps the '?' after `not null` too, and for a value that is one of two interfaces.
    [Theory]
    [InlineData("FindNumber(Id).Then(n => n is var v ? Ok(v) : Ok(n))")]
    [InlineData("FindNumber(Id).Then(n => n switch { var v => Ok(v) })")]
    [InlineData("FindNumber(Id).Then(n => n switch { var w and var v => Ok(v) })")]
    [InlineData("FindNumber(Id).Then(n => n switch { _ and var v => Ok(v) })")]
    [InlineData("FindNumber(Id).Then(n => (n, Id) is (var v, 5) ? Ok(v) : Ok(n))")]
    [InlineData("FindNumber(Id).Then(n => n switch { ({ } or null) and var v => Ok(v) })")]
    [InlineData("FindNumber(Id).Then(n => n is (5 or null) and var v ? Ok(v) : Ok(n))")]
    [InlineData("FindNumber(Id).Then(n => n is (> 1 or null) and var v ? Ok(v) : Ok(n))")]
    [InlineData("FindNumber(Id).Then(n => n switch { (int or null) and var v => Ok(v) })")]
    [InlineData("FindBlock(Id).Then(l => l is ([_, ..] or null) and var v ? Ok(v) : Ok(l))")]
    [InlineData("FindArea(Id).Then(n => n is ((_, 2) or null) and var v ? Ok(v) : Ok(n))")]
    [InlineData("FindNumber(Id).Then(n => n is ({ } or not null) and var v ? Ok(v) : Ok(n))")]
    [InlineData("FindNumber(Id).Then(n => n is not null and var v ? Ok(v) : Ok(n))")]
    [InlineData("FindNumber(Id).Then(n => n is not > 1 and var v ? Ok(v) : Ok(n))")]
    [InlineData("FindNumber(Id).Then(n => n is not (not { }) and var v ? Ok(v) : Ok(n))")]
    [InlineData("FindNumber(Id).Then(n => n is not { } ? Ok(n) : Ok(n))")]
    [InlineData("FindNumber(Id).Then(n => n is (IComparable or IFormattable) and var v ? Ok(v) : Ok(n))")]
    [InlineData("FindNumber(Id).Then(n => n is (IComparable { } or IFormattable { }) and var v ? Ok(v) : Ok(n))")]
    public async Task Generate_Should_KeepTheNullableType_When_ThePatternDoesNotChangeIt(string source)
        => await AssertSameAsync($"({source}).Map(y => Data.Kind(y))");

    [Theory]
    [InlineData("FindName(Id).Then(n => n is not null ? Ok(n) : Ok(\"b\"))")]
    [InlineData("FindName(Id).Then(n => n is null ? Error(new Busy()) : Ok(n))")]
    [InlineData("FindNumber(Id).Then(n => n is not null ? Ok(n) : Ok((int?)1))")]
    [InlineData("FindNumber(Id).Then(n => n.HasValue ? Ok(n.Value) : Ok(1))")]
    [InlineData("FindName(Id).Then(n => n switch { null => Ok(\"b\"), _ => Ok(n) })")]
    [InlineData("FindName(Id).Then(n => n switch { null => Ok(\"b\"), var s => Ok(s) })")]
    [InlineData("Within(FindName(Id).Then(n => n != null ? Ok(n) : Ok(\"b\")))")]
    [InlineData("from n in FindName(Id) from s in (n is null ? Error(new Busy()) : Ok(n)) let t = s select t")]
    public async Task Generate_Should_NotWarn_When_AConditionProvesThatTheStepValueIsNotNull(string source)
        => await AssertSameAsync($"({source}).Map(y => Data.Kind(y))");

    [Theory]
    [InlineData("FindName(Id).Then(n => n is not null ? Count(1).Map(c => n) : GetName(1))")]
    [InlineData("FindName(Id).Then(n => n is null ? GetName(1) : Count(1).Map(c => n))")]
    [InlineData("FindName(Id).Then(n => n is not null ? Count(1).Map(c => n).Map(d => d) : GetName(1))")]
    [InlineData("FindName(Id).Then(n => n is not null ? Count(1).Map(c => { return n; }) : GetName(1))")]
    [InlineData(
        "FindName(Id).Then(n => n is not null ? Count(1).Map(c => { if (c > 1) { return \"x\"; } return n; }) : GetName(1))")]
    [InlineData("FindName(Id).Then(n => n is not null ? Count(1).Map(c => (n, c)) : Ok((\"b\", 1))).Map(y => y.Item1)")]
    [InlineData(
        "FindName(Id).Then(n => n is not null ? (Id > 1 ? Count(1).Map(c => n) : Count(2).Map(c => n)) : GetName(1))")]
    [InlineData(
        "FindName(Id).Then(n => n switch { null => GetName(1), { Length: 2 } => Count(2).Map(c => n), _ => Count(3).Map(c => n + c) })")]
    [InlineData("Within(FindName(Id).Then(n => n is not null ? Count(1).Map(c => n) : GetName(1)))")]
    [InlineData("from n in FindName(Id) from m in (n is not null ? from c in Count(1) select n : GetName(1)) select m")]
    [InlineData(
        "from n in FindName(Id) from m in (n is not null ? from c in Count(1) let k = n select k : GetName(1)) select m")]
    [InlineData("from n in FindName(5) from m in (Id > 0 ? from c in Count(1) select n : GetName(1)) select m")]
    [InlineData("FindNumber(Id).Then(n => n is not null ? Count(1).Map(c => n) : FindNumber(2))")]
    // The parameter of the last lambda has the name of the pattern variable.
    [InlineData(
        "FindTag(Id).Then(p => p is { } q ? Count(1).Map(c => q.Note) : GetTag(Id).Map(q => q.Note)).Map(y => y ?? \"none\")")]
    [InlineData("FindNumber(Id).Then(n => n is { } t ? Ok(\"a\") : FindName(2).Then(t => Ok(t))).Map(y => y ?? \"none\")")]
    public async Task Generate_Should_NotWarn_When_AnOperationInABranchGivesTheNarrowedValue(string source)
        => await AssertSameAsync($"({source}).Map(y => Data.Kind(y))");

    [Theory]
    [InlineData("p is { } v ? Ok(v) : Ok(((string?)\"q\", (int?)1))")]
    [InlineData("p is (_, _) and var v ? Ok(v) : Ok(((string?)\"q\", (int?)1))")]
    [InlineData("p switch { (_, _) and var v => Ok(v), _ => Ok(((string?)\"q\", (int?)1)) }")]
    public async Task Generate_Should_KeepTheNullablePartsOfATuple_When_ThePatternExcludesNull(string choice)
        => await AssertSameAsync($"FindPair(Id).Then(p => {choice}).Map(y => Data.Kind(y))");

    // C# infers T from both arguments, so the child has the '?' of the value.
    [Theory]
    [InlineData("from s in FindName(Id) from n in Lead(s, Ok(\"x\")) select n ?? \"none\"")]
    [InlineData("FindName(Id).Then(s => Lead(s, Ok(\"x\"))).Map(n => n ?? \"none\")")]
    [InlineData("FindName(Id).Then(s => Lead(next: Ok(\"x\"), value: s)).Map(n => n ?? \"none\")")]
    [InlineData("from s in FindName(Id) from n in Trail(Ok(\"x\"), s) select n ?? \"none\"")]
    [InlineData("from s in FindName(Id) from n in Lead(s, GetName(1)) select n ?? \"none\"")]
    [InlineData("from e in FindEntry(Id) from n in Lead(e, GetEntry(1)) select n?.Name ?? \"none\"")]
    [InlineData("from s in FindNumber(Id) from n in Lead(s, FindNumber(1)) select Data.Kind(n)")]
    [InlineData(
        "FindName(Id).Then(s => s is { } t ? Lead(t, Ok(\"x\")) : Lead(\"b\", Ok(\"b\"))).Map(n => Data.Kind(n))")]
    [InlineData(
        "FindName(Id).Then(s => s switch { null => Lead(\"b\", Ok(\"b\")), _ => Lead(s, Ok(\"x\")) }).Map(n => Data.Kind(n))")]
    public async Task Generate_Should_InferOneType_When_AWrapperTakesANullableValueAndAChild(string body)
        => await AssertSameAsync(body);

    [Theory]
    [InlineData("s switch { null => Named(\"none\", Count(1)), _ => Named(s, Count(2)) }")]
    [InlineData("s switch { null => Titled(\"none\", Count(1)), _ => Titled(s, Count(2)) }")]
    [InlineData("s switch { not null => Titled(s, Count(2)), _ => Titled(\"none\", Count(1)) }")]
    [InlineData("s switch { { } t => Titled(t, Count(2)), _ => Titled(\"none\", Count(1)) }")]
    [InlineData("s switch { null => Titled(\"none\", Count(1)), var t => Titled(t, Count(2)) }")]
    [InlineData("s switch { null => Show(\"none\"), _ => Show(s) }")]
    [InlineData("s switch { _ when s is null => Show(\"none\"), _ => Show(s) }")]
    [InlineData("s switch { null => Count(1), _ => Count(2).Map(c => c + s.Length) }")]
    [InlineData(
        "s switch { null => Titled(\"none\", Count(1)), { } t when t.Length > 9 => Titled(t, Count(2)), _ => Titled(s, Count(3)) }")]
    [InlineData(
        "s switch { null => Titled(\"none\", Count(1)), _ => Id > 3 ? Titled(s, Count(2)) : Titled(s + s.Length, Count(3)) }")]
    [InlineData("s switch { null => Show(\"none\"), { } t => Show(nameof(t) + s.Length) }")]
    [InlineData("Id switch { 5 when s != null => Titled(s, Count(2)), _ => Titled(\"none\", Count(1)) }")]
    [InlineData(
        "(s, Id) switch { (null, _) => Titled(\"none\", Count(1)), (not null, 5) => Titled(s, Count(2)), _ => Titled(s, Count(3)) }")]
    [InlineData(
        "s?.Length switch { null => Titled(\"none\", Count(1)), 2 => Titled(s, Count(2)), { } t => Titled(s, Count(t)) }")]
    [InlineData("s is null ? Titled(\"none\", Count(1)) : s switch { var t => Titled(t, Count(2)) }")]
    [InlineData("s switch { Data.None => Show(\"none\"), _ => Show(s) }")]
    [InlineData("s switch { var t => Show(t ?? \"none\") }")]
    [InlineData("(s, Id) switch { (null, 7) => Show(\"none\"), (var t, _) => Show(t ?? \"none\") }")]
    [InlineData("(s, Id) switch { var (t, i) => Show((t ?? \"none\") + i) }")]
    [InlineData("Data.Box(s) switch { int => Show(\"int\"), var t => Show(t is null ? \"none\" : \"some\") }")]
    public async Task Generate_Should_NotWarn_When_ASwitchArmProvesThatTheArgumentIsNotNull(string choice)
        => await AssertSameAsync($"FindName(Id).Then(s => {choice}).Map(y => Data.Kind(y))");

    [Theory]
    [InlineData("_ when s != null => Titled(s, Count(2)), _ => Titled(\"none\", Count(1))")]
    [InlineData("_ when s is null => Titled(\"none\", Count(1)), _ => Titled(s, Count(2))")]
    [InlineData("Busy when s is { } t => Titled(t + s, Count(2)), _ => Titled(\"none\", Count(1))")]
    [InlineData("Busy b when b.ToString() != s && s != null => Named(s ?? \"\", Count(2)), _ => Count(1).Map(c => c)")]
    public async Task Generate_Should_NotWarn_When_TheGuardOfAnErrorSwitchProvesThatTheArgumentIsNotNull(string arms)
        => await AssertSameAsync(
            $"FindName(Id).Then(s => Fail(Id).OrElse(e => e switch {{ {arms} }})).Map(y => Data.Kind(y))");

    // The error is a Late with the note "late" for the id 5, and one without a note for the id -5.
    [Theory]
    [InlineData("Late l when l.Code > 1 && s != null => Titled(s, Count(l.Code)), _ => Titled(\"none\", Count(1))")]
    [InlineData("Late l when l.Note != null => Titled(l.Note, Count(2)), _ => Titled(\"none\", Count(1))")]
    [InlineData("Late { Note: { } t } l when l.Code > 1 && s is { } => Titled(s + t, Count(l.Code)), _ => Count(1)")]
    [InlineData("Late (_, var code) when code > 1 && s != null => Titled(s, Count(code)), _ => Count(1)")]
    [InlineData("Late l when l.Code > 90 || s is null => Count(1), Late => Titled(s, Count(2)), _ => Count(3)")]
    [InlineData("Late l when l.Code > 90 || s is null => Count(1), Late m => Titled(s, Count(m.Code)), _ => Count(3)")]
    [InlineData("Late when s is null => Count(1), Busy => Count(2), Late => Titled(s, Count(3)), _ => Count(4)")]
    [InlineData("var x when s is null => Count(1), _ => Titled(s, Count(3))")]
    [InlineData(
        "_ when s is null => Count(1), Late l when l.Code > 1 => Titled(s, Count(l.Code)), _ => Titled(s, Count(3))")]
    [InlineData(
        "Late l when l.Code is var c && c > 1 && s != null => Id > 2 ? Titled(s, Count(c)) : Count(1), _ => Count(1)")]
    [InlineData("(Late or Busy) and var l when s != null => Titled(s, Count(2)), _ => Count(1)")]
    public async Task Generate_Should_NotWarn_When_AGuardReadsTheErrorThatItsPatternTakes(string arms)
        => await AssertSameAsync(
            $"FindName(Id).Then(s => Delay(Id).OrElse(e => e switch {{ {arms} }})).Map(y => Data.Kind(y))");

    [Fact]
    public async Task Generate_Should_NotWarn_When_AGuardProvesThatAPartOfAMappedErrorIsNotNull()
        => await AssertSameAsync(
            "Delay(Id).MapError(e => e switch { Late l when l.Note != null => new Missing(l.Note), _ => new Missing(\"n\") })"
                + ".Map(y => Data.Kind(y))");

    [Theory]
    [InlineData("(Data.Find(s, out var t) ? t.Length : 0) switch { > 0 when s is { } => Show(s), _ => Show(\"n\") }")]
    [InlineData(
        "(s is { Length: var l } && l > 1, Id) switch { (true, _) when s != null => Show(s), _ => Show(\"n\") }")]
    [InlineData(
        "(s is { } t ? t : null) switch { null => Show(\"n\"), { } u when s != null => Show(u + s.Length), _ => Show(\"m\") }")]
    [InlineData(
        "(s is { } t ? 1 : 0) switch { 1 when s != null => (Id is var w ? w : 0) switch { > 1 => Show(s), _ => Show(\"n\") }, _ => Show(\"m\") }")]
    public async Task Generate_Should_NotWarn_When_TheSubjectOfASwitchDeclaresAVariable(string choice)
        => await AssertSameAsync($"FindName(Id).Then(s => {choice}).Map(y => Data.Kind(y))");

    // Each of these reads an arm before the one that gives the value, though another arm has a similar test.
    [Theory]
    [InlineData("Id switch { 5 when s is null => Show(\"n\"), 5 => Show(s), _ => Show(\"m\") }")]
    [InlineData("Id switch { _ when s is null => Show(\"n\"), 5 when s is null => Show(\"m\"), _ => Show(s) }")]
    [InlineData(
        "Id switch { _ when 2 > 1 && s is null => Show(\"n\"), _ when 1 > 2 && s is null => Show(\"m\"), _ => Show(s) }")]
    [InlineData(
        "Id switch { 1 when s is null => Show(\"n\"), 5 when s is null => Show(\"m\"), > 0 and < 6 and not 1 => Show(\"o\"), _ => Show(\"p\") }")]
    [InlineData(
        "Id switch { > 3 when s is null => Show(\"n\"), > 1 when s is null => Show(\"m\"), > 2 => Show(s), _ => Show(\"o\") }")]
    [InlineData(
        "Id switch { _ when s is null || s.Length > 8 => Show(\"n\"), _ when s.Length > 7 => Show(s), _ => Show(s) }")]
    [InlineData("Id switch { 1 or 5 when s is null => Show(\"n\"), 5 => Show(s), _ => Show(\"m\") }")]
    [InlineData("(Id, 1) switch { (5, _) when s is null => Show(\"n\"), (5, 1) => Show(s), _ => Show(\"m\") }")]
    [InlineData(
        "(true, Id) switch { (true, 1) when s is null => Show(\"n\"), (var b, 5) when b && s != null => Show(s), _ => Show(\"m\") }")]
    [InlineData(
        "Id switch { _ when s is null || s.Length > 8 => Show(\"n\"), _ when s is null || s.Length > 9 => Show(\"m\"), _ => Show(s) }")]
    [InlineData(
        "Id switch { _ when 1 > 2 || s is null => Show(\"n\"), _ when 2 > 1 || s is null => Show(s), _ => Show(\"m\") }")]
    public async Task Generate_Should_NotWarn_When_OnlySomeArmsBeforeTheArmMatter(string choice)
        => await AssertSameAsync($"FindName(Id).Then(s => {choice}).Map(y => Data.Kind(y))");

    // Two arms declare the same name, and the copy of the second one takes it as a parameter.
    [Fact]
    public async Task Generate_Should_KeepTheVariablesApart_When_TwoArmsDeclareTheSameName()
        => await AssertSameAsync(
            "FindEntry(Id).Then(e => e switch { null => Show(\"n\"), { Note: { } t } when t.Length > 9 => Show(t), "
                + "{ Note: { } t } => Show(t + e.Name.Length), _ => Show(e.Name) })");

    [Theory]
    [InlineData("c => FindSame(c, Id).Then(v => v is { } s ? Ok(s) : Ok(c))")]
    [InlineData("c => FindSame(c, Id).Then(v => v is not null ? Ok(v) : Ok(c))")]
    [InlineData("c => FindSame(c, Id).Then(v => v switch { null => Ok(c), _ => Ok(v) })")]
    [InlineData("c => FindSame(c, Id).Then(v => v is { } s ? Lead(s, Ok(c)) : Lead(c, Ok(c)))")]
    public async Task Generate_Should_NotWarn_When_TheValueHasTheTypeOfATypeParameter(string next)
        => await AssertSameAsync("Same(GetName(7), Id)", $"Child.Then({next})");

    // Nothing proves that the value is not null here, so the warning belongs to the authored code.
    [Theory]
    [InlineData("FindName(Id).Then(n => Id > 0 ? Ok(n) : Ok(n)).Map(y => y.Trim())", "CS8602")]
    [InlineData("FindName(Id).Then(n => n is not null || Id > 0 ? Ok(n) : Ok(n)).Map(y => y.Trim())", "CS8602")]
    [InlineData("FindName(Id).Then(s => s is (null or \"n5\") and var v ? Show(v) : Show(\"b\"))", "CS8604")]
    [InlineData(
        "FindNumber(Id).Then(n => n is ({ } or null) and var v ? Ok(v) : Ok(n)).Map(y => Data.Kind(y))",
        "CS8794")]
    [InlineData("FindName(Id).Then(s => Lead(s, Ok(\"x\"))).Map(n => n.Trim())", "CS8602")]
    [InlineData("FindName(Id).Then(s => Lead<string>(s, Ok(\"x\"))).Map(n => n.Trim())", "CS8604")]
    [InlineData("FindName(Id).Then(s => Id switch { 5 => Show(s), _ => Show(\"none\") })", "CS8604")]
    [InlineData("FindName(Id).Then(s => s switch { null => Show(s), _ => Show(s) })", "CS8604")]
    [InlineData("FindName(Id).Then(s => s switch { { Length: 2 } => Show(\"two\"), _ => Show(s) })", "CS8604")]
    [InlineData("FindName(Id).Then(s => s switch { null when Id > 9 => Show(\"none\"), _ => Show(s) })", "CS8604")]
    [InlineData(
        "FindName(Id).Then(s => Fail(Id).Map(n => \"x\").OrElse(e => e switch { Busy when s is null => Show(\"none\"), _ => Show(s) }))",
        "CS8604")]
    [InlineData(
        "FindName(Id).Then(s => Id switch { 5 when s != null || Id > 1 => Show(s), _ => Show(\"b\") })",
        "CS8604")]
    [InlineData("FindName(Id).Then(n => n switch { var s => Ok(s) }).Map(y => y.Trim())", "CS8602")]
    [InlineData("FindName(Id).Then(n => n is var s && Id > 0 ? Ok(s) : Ok(n)).Map(y => y.Trim())", "CS8602")]
    [InlineData("FindName(Id).Then(s => (s, Id) switch { (null, 7) => Show(\"n\"), (var t, _) => Show(t) })", "CS8604")]
    [InlineData("FindName(Id).Then(s => s switch { Data.None when Id > 9 => Show(\"n\"), _ => Show(s) })", "CS8604")]
    [InlineData(
        "FindName(Id).Then(n => Id > 0 ? Count(1).Map(c => n) : Count(2).Map(c => n)).Map(y => y.Trim())",
        "CS8602")]
    [InlineData(
        "FindName(Id).Then(n => Id > 0 ? Count(1).Map(c => (n, c)) : Ok((\"b\", 1))).Map(y => y.Item1.Trim())",
        "CS8602")]
    [InlineData(
        "FindName(Id).Then(s => Delay(Id).Map(n => \"x\").OrElse(e => e switch { Late l when l.Code > 1 || s != null => Show(s), _ => Show(\"b\") }))",
        "CS8604")]
    [InlineData(
        "Delay(Id).Map(n => \"x\").OrElse(e => e switch { Late l when l.Code > 1 => Show(l.Note), _ => Show(\"b\") })",
        "CS8604")]
    [InlineData(
        "FindName(Id).Then(s => Delay(Id).Map(n => \"x\").OrElse(e => e switch { Late l when l.Code > 1 && s is null => Show(\"b\"), Late => Show(s), _ => Show(\"c\") }))",
        "CS8604")]
    [InlineData(
        "FindName(Id).Then(s => Delay(Id).Map(n => \"x\").OrElse(e => e switch { Busy when s is null => Show(\"b\"), Late => Show(s), _ => Show(\"c\") }))",
        "CS8604")]
    [InlineData(
        "FindName(Id).Then(s => (Data.Find(s, out var t) ? t.Length : 0) switch { > 0 when s != null || Id > 1 => Show(s), _ => Show(\"b\") })",
        "CS8604")]
    [InlineData(
        "FindName(Id).Then(s => Id switch { 1 when s is null => Show(\"b\"), 5 => Show(s), _ => Show(\"c\") })",
        "CS8604")]
    [InlineData(
        "FindName(Id).Then(s => Id switch { > 3 when s is null => Show(\"b\"), > 1 => Show(s), _ => Show(\"c\") })",
        "CS8604")]
    [InlineData(
        "GetName(Id).Then(s => Id switch { 1 when s != null && s.Length > 1 => Show(\"b\"), 2 when s != null && s.Length > 2 => Show(\"c\"), _ => Show(s) })",
        "CS8604")]
    [InlineData(
        "GetName(Id).Then(s => Id switch { > 9 when s != null && s.Length > 1 => Show(\"b\"), > 3 when s != null && s.Length > 2 => Show(\"c\"), > 2 => Show(s), _ => Show(\"d\") })",
        "CS8604")]
    public void Generate_Should_KeepTheAuthoredWarning_When_TheValueMayBeNull(string body, string id)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(body, "Child", isReferenced).Run();

            // assert
            var warnings = run
                .Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
                .ToLookup(
                    diagnostic => run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree),
                    static diagnostic => (diagnostic.Id, diagnostic.Location.GetMappedLineSpan().Span.Start));
            Assert.Empty(run.GeneratorDiagnostics);
            Assert.Equal(id, Assert.Single(warnings[true]).Id);
            Assert.Equal(warnings[true], warnings[false].Distinct());
        }
    }

    // C# warns where the value that may be null meets another branch.
    [Theory]
    [InlineData("n is var s ? Ok(s) : Ok(\"b\")", false)]
    [InlineData("n switch { \"a\" => Ok(\"b\"), var s => Ok(s) }", false)]
    [InlineData("Id > 0 ? Ok(\"b\") : Ok(n)", false)]
    [InlineData("Id > 0 ? Count(1).Map(c => n) : GetName(1)", true)]
    [InlineData("Id > 0 ? Count(1).Map(c => { return n; }) : GetName(1)", true)]
    [InlineData("n is null ? Count(1).Map(c => n) : GetName(1)", true)]
    public void Generate_Should_WarnAsCSharp_When_OnlyOneBranchMayBeNull(string choice, bool isReadWithWarning)
        => AssertReadWarning($"FindName(Id).Then(n => {choice}).Map(y => y.Trim())", isReadWithWarning);

    [Theory]
    [InlineData("n is { } and [var v, ..] ? Ok(v) : Ok(\"b\")")]
    [InlineData("n is [var v, ..] ? Ok(v) : Ok(\"b\")")]
    public void Generate_Should_WarnAsCSharp_When_AnElementOfTheListMayBeNull(string choice)
        => AssertReadWarning(
            $"Ok(new string?[] {{ null }}).Then(n => {choice}).Map(y => y.Trim())",
            isReadWithWarning: false);

    // C# reports these at the branch. The generated code gives no second warning there.
    [Theory]
    [InlineData("n is Data.None and var v ? Ok(v) : Ok(\"b\")")]
    [InlineData("n switch { ({ } or null) and var v when Id > 0 => Ok(v), _ => Ok(\"b\") }")]
    public void Generate_Should_LeaveTheWarningToTheAuthoredCode_When_AMatchedValueMayBeNull(string choice)
        => AssertReadWarning($"FindName(Id).Then(n => {choice}).Map(y => y.Trim())", isReadWithWarning: false);

    [Fact]
    public void Generate_Should_LeaveTheWarningToTheAuthoredCode_When_ASliceMayHaveNullElements()
        => AssertReadWarning(
            "Ok(new string?[] { null }).Then(n => n is [_, .. var v] ? Ok(v) : Ok(new string[] { \"b\" }))"
                + ".Map(y => y.Length + \"\")",
            isReadWithWarning: false);

    // A known fault: C# gives no warning here. The other rows of this class keep such warnings out.
    [Theory]
    [InlineData(false, "CS8603")]
    [InlineData(true, "CS8620")]
    public void Generate_Should_StillGiveAFalseWarning_When_AWrapperTakesTheDefaultLiteralBesideAChild(
        bool isReferenced,
        string id)
    {
        // act
        var run = Create("Lead(default, Ok(\"x\")).Map(n => n ?? \"none\")", "Child", isReferenced).Run();

        // assert
        var warning = Assert.Single(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal(id, warning.Id);
        Assert.False(run.Input.ContainsSyntaxTree(warning.Location.SourceTree));
    }

    private static void AssertReadWarning(string body, bool isReadWithWarning)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(body, "Child", isReferenced).Run();

            // assert
            var warnings = run
                .Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
                .ToLookup(
                    diagnostic => run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree),
                    static diagnostic => diagnostic.Id);
            Assert.Empty(run.GeneratorDiagnostics);
            Assert.Equal(isReadWithWarning ? ["CS8602", "CS8619"] : ["CS8619"], warnings[true].Order());
            Assert.Equal(isReadWithWarning ? ["CS8602"] : [], warnings[false]);
        }
    }

    private static async Task AssertSameAsync(string body, string generic = "Child")
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(body, generic, isReferenced).Run();

            // assert
            run.AssertValid();
            var library = isReferenced ? s_library.Value : null;
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Caller", 5);
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Caller", -5);
        }
    }

    private static CompilationTest Create(string body, string generic, bool isReferenced)
    {
        var test = new CompilationTest(
            $$"""
            using System;
            using System.Collections.Immutable;
            using Foam;
            using Lib;
            using static App.SExtensions;
            using static Foam.Flow;
            using static Lib.SExtensions;
            namespace App;
            [Step] public partial record Caller(int Id) { private IStep<string> Execute() => {{body}}; }
            public static partial class S
            {
                [Step] public partial record Same<T>(IStep<T> Child, int Id) where T : class { private IStep<T> Execute() => {{generic}}; }
            }
            """,
            reference: isReferenced ? MetadataReference.CreateFromImage(s_library.Value) : null);
        if (!isReferenced)
        {
            test.Add(Library, "Library.cs");
        }
        return test;
    }
}
