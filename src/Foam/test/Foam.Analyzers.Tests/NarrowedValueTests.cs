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
            using static App.Steps;
            using static Foam.Flow;
            using static Lib.Steps;
            namespace App;
            [Step] public partial record Caller(int Id) { private IStep<string> Execute() => {{body}}; }
            [Step] public partial record Same<T>(IStep<T> Child, int Id) where T : class { private IStep<T> Execute() => {{generic}}; }
            """,
            reference: isReferenced ? MetadataReference.CreateFromImage(s_library.Value) : null);
        if (!isReferenced)
        {
            test.Add(Library, "Library.cs");
        }
        return test;
    }
}
