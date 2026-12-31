using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A wrapper takes a value and a child step of one type parameter, and both are tuples. C# keeps the name of an element
/// only when the value and the child agree on it. Each body runs with the id 5, and with the id -5, with the wrapper in
/// the same project and in a referenced one.
/// </summary>
public sealed class WrapperTupleTests
{
    private const string Library = """
        using System.Collections.Generic;
        using Foam;
        using static Foam.Flow;
        namespace Lib;
        public static partial class S
        {
            [Step] public partial record Lead<T>(T Value, IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => Pick.Id < 0 ? Value : n); }
            [Step] public partial record Trail<T>(IStep<T> Next, T Value) { private IStep<T> Execute() => Next.Map(n => Pick.Id < 0 ? Value : n); }
            [Step] public partial record LeadTwo<T>(T First, T Second, IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => Pick.Id < 0 ? First : Second); }
            [Step] public partial record Many<T>(List<T> Values, IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => Pick.Id < 0 ? Values[0] : n); }
            [Step] public partial record Named((int Number, string Text) Value, IStep<(int Number, string Text)> Next)
            {
                private IStep<(int Number, string Text)> Execute() => Next.Map(n => (n.Number + Value.Number, n.Text + Value.Text));
            }
            [Step] public partial record Within<T>(IStep<T> Child) { private IStep<T> Execute() => Child.Map(v => v); }
        }
        public static class Pick { public static int Id { get; set; } }
        """;

    private const string Steps = """
        using System.Collections.Generic;
        using Foam;
        using Lib;
        using static Foam.Flow;
        using static Lib.SExtensions;
        using static App.SExtensions;
        namespace App;
        public static partial class S
        {
            [Step] public partial record GetPair(int Id) { private (int Number, string Text) Execute() { Pick.Id = Id; return (Id, "p" + Id); } }
            [Step] public partial record GetPlain(int Id) { private (int, string) Execute() { Pick.Id = Id; return (Id, "u" + Id); } }
            [Step] public partial record GetWide(int Id) { private (long Number, string Text) Execute() { Pick.Id = Id; return (Id, "w" + Id); } }
            [Step] public partial record GetNested(int Id) { private ((int A, int B) Point, string Text) Execute() { Pick.Id = Id; return ((Id, 2), "n" + Id); } }
            [Step] public partial record GetPairs(int Id) { private List<(int Number, string Text)> Execute() { Pick.Id = Id; return [(Id, "l" + Id)]; } }
            [Step] public partial record Write(int Number, string Text) { private string Execute() => Text + "=" + Number; }
        }
        public static class Data
        {
            public static string Kind((int, string) value) => "int " + value;
            public static string Kind((long, string) value) => "long " + value;
        }

        """;

    private static readonly Lazy<byte[]> s_library = new(static () => EmitLibrary(legacy: false));
    private static readonly Lazy<byte[]> s_legacyLibrary = new(static () => EmitLibrary(legacy: true));

    private static byte[] EmitLibrary(bool legacy)
    {
        var library = legacy ? LegacyFactoryFixture.Ungroup(Library) : Library;
        var run = new CompilationTest(library, "Shared").Run();
        run.AssertValid();
        using var image = new MemoryStream();
        Assert.True(run.Output.Emit(image).Success);
        return image.ToArray();
    }

    [Theory]
    [InlineData("Lead((1, \"q\"), GetPair(Id)).Map(y => Data.Kind(y) + y.Item1 + y.Item2)")]
    [InlineData("Lead((1, \"q\"), GetPlain(Id)).Map(y => Data.Kind(y) + y.Item1)")]
    [InlineData("Lead((Number: 1, Text: \"q\"), GetPlain(Id)).Map(y => Data.Kind(y) + y.Item1)")]
    [InlineData("Lead((Number: 1, Text: \"q\"), GetPair(Id)).Map(y => Data.Kind(y) + y.Number + y.Text)")]
    [InlineData("Lead((Count: 1, Text: \"q\"), GetPair(Id)).Map(y => Data.Kind(y) + y.Item1 + y.Text)")]
    [InlineData("Trail(GetPair(Id), (1, \"q\")).Map(y => Data.Kind(y) + y.Item1 + y.Item2)")]
    [InlineData("LeadTwo((Number: 1, Text: \"q\"), (2, \"r\"), GetPair(Id)).Map(y => Data.Kind(y) + y.Item1)")]
    [InlineData("Lead((1, \"q\"), GetWide(Id)).Map(y => Data.Kind(y) + y.Item1 + y.Item2)")]
    [InlineData("Lead(((1, \"q\")), GetWide(Id)).Map(y => Data.Kind(y) + y.Item1 + y.Item2)")]
    [InlineData("Lead((Number: 1, Text: \"q\"), GetWide(Id)).Map(y => Data.Kind(y) + y.Number + y.Text)")]
    [InlineData("GetPlain(Id).Then(p => Lead(p, GetWide(Id))).Map(y => Data.Kind(y) + y.Number + y.Text)")]
    [InlineData("Lead<(int, string)>((1, \"q\"), GetPair(Id)).Map(y => y.Item1 + y.Item2)")]
    [InlineData("Lead(value: (1, \"q\"), next: GetPair(Id)).Map(y => y.Item1 + y.Item2)")]
    [InlineData("Lead(next: GetPair(Id), value: (1, \"q\")).Map(y => y.Item1 + y.Item2)")]
    [InlineData("Lead((1, \"q\"), GetPair(Id).Map(p => p)).Map(y => y.Item1 + y.Item2)")]
    [InlineData("Lead((1, \"q\"), Id > 0 ? GetPair(Id) : GetPair(3)).Map(y => y.Item1 + y.Item2)")]
    [InlineData("LeadTwo(default, (1, \"q\"), GetPair(Id)).Map(y => Data.Kind(y) + y.Item1 + y.Item2)")]
    [InlineData("GetPair(Id).Trail((1, \"q\")).Map(y => Data.Kind(y) + y.Item1 + y.Item2)")]
    [InlineData("GetPair(Id).Then(p => GetPlain(Id).Trail(p)).Map(y => Data.Kind(y) + y.Item1)")]
    [InlineData("Lead(((1, 2), \"q\"), GetNested(Id)).Map(y => y.Item1.Item1 + y.Item2)")]
    [InlineData("Lead((Point: (1, 2), \"q\"), GetNested(Id)).Map(y => y.Point.Item1 + y.Item2)")]
    [InlineData("Lead(((A: 1, B: 2), Text: \"q\"), GetNested(Id)).Map(y => y.Item1.A + y.Text)")]
    [InlineData("Lead(new List<(int, string)> { (1, \"q\") }, GetPairs(Id)).Map(y => y[0].Item1 + y[0].Item2)")]
    [InlineData("Many(new List<(int, string)> { (1, \"q\") }, GetPair(Id)).Map(y => y.Item1 + y.Item2)")]
    [InlineData("Lead(default, GetPair(Id)).Map(y => y.Number + y.Text)")]
    [InlineData("Lead<(int Number, string Text)>((1, \"q\"), GetPair(Id)).Map(y => y.Number + y.Text)")]
    [InlineData("Named((1, \"q\"), GetPair(Id)).Map(y => y.Number + y.Text)")]
    [InlineData("Lead((1, \"q\"), Within(GetPair(Id))).Map(y => y.Item1 + y.Item2)")]
    [InlineData("Within(Lead((1, \"q\"), GetPair(Id))).Map(y => y.Item1 + y.Item2)")]
    [InlineData("Lead((1, \"q\"), GetPair(Id)).Then(y => Write(y.Item1, y.Item2))")]
    [InlineData("from y in Lead((1, \"q\"), GetPair(Id)) from w in Write(y.Item1, y.Item2) select w")]
    [InlineData("GetPlain(Id).Then(p => Lead(p, GetPair(Id))).Map(y => y.Item1 + y.Item2)", true)]
    [InlineData("GetPair(Id).Then(p => Lead(p, GetPlain(Id))).Map(y => y.Item1 + y.Item2)")]
    [InlineData("GetPair(Id).Then(p => Lead(p, GetPair(Id))).Map(y => y.Number + y.Text)")]
    [InlineData("Lead((1, \"q\"), Ok((Number: Id, Text: \"o\"))).Map(y => y.Item1 + y.Item2)")]
    [InlineData("Lead((1, \"q\"), GetPlain(Id).Map(p => (Number: p.Item1, Text: p.Item2))).Map(y => y.Item1 + y.Item2)")]
    [InlineData("GetPair(Id).Map(p => (Number: p.Number, Text: p.Text)).Trail((1, \"q\")).Map(y => y.Item1 + y.Item2)")]
    [InlineData("Lead((1, Id > 0 ? \"q\" : null), GetPair(Id)).Map(y => y.Item1 + y.Item2)")]
    [InlineData("Lead((1, Id > 0 ? \"q\" : null), GetPair(Id).Map(p => p)).Map(y => y.Item1 + y.Item2)")]
    // The value can be null and drops the names of the child.
    [InlineData("Lead((1, Id > 0 ? \"q\" : null), Ok((Number: Id, Text: \"o\"))).Map(y => y.Item1 + y.Item2)")]
    [InlineData("Ok((Number: Id, Text: \"o\")).Trail((1, Id > 0 ? \"q\" : null)).Map(y => y.Item1 + y.Item2)")]
    [InlineData("Lead(((1, 2), Id > 0 ? \"q\" : null), Ok((Point: (A: Id, B: 2), Text: \"o\"))).Map(y => y.Item1.Item1 + y.Item2)")]
    [InlineData("Lead((1, Id > 0 ? \"q\" : null), Id > 0 ? Ok((Number: Id, Text: \"o\")) : Ok((Number: 3, Text: \"e\"))).Map(y => y.Item1 + y.Item2)")]
    public async Task Generate_Should_KeepTheNamesThatAgree_When_AWrapperTakesATuple(
        string body,
        bool legacyWhenReferenced = false)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var legacy = isReferenced && legacyWhenReferenced;
            var run = Create(body, isReferenced, legacy).Run();

            // assert
            Assert.Empty(await run.AnalyzeAsync());
            var found = ReadDiagnostics(run, DiagnosticSeverity.Warning);
            Assert.All(found[false], warning => Assert.Contains(warning, found[true]));
            // C# warns that it ignores a name of the value, or that the child has no null in its type.
            Assert.All(found[true], static warning => Assert.Contains(warning.Id, new[] { "CS8123", "CS8620" }));
            var library = isReferenced ? LibraryImage(legacy) : null;
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Caller", 5);
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Caller", -5);
        }
    }

    // C# rejects the authored code. The generated code repeats that error at the same place and adds none.
    [Theory]
    [InlineData("Lead((1, \"q\"), GetPair(Id)).Map(y => y.Number + \"\")", "CS1061")]
    [InlineData("Lead((Count: 1, Text: \"q\"), GetPair(Id)).Map(y => y.Count + \"\")", "CS1061")]
    [InlineData("Lead(((1, 2), \"q\"), GetNested(Id)).Map(y => y.Point + \"\")", "CS1061")]
    [InlineData("Lead(new List<(int, string)>(), GetPairs(Id)).Map(y => y[0].Number + \"\")", "CS1061")]
    [InlineData("GetPlain(Id).Then(p => Lead(p, GetPair(Id))).Map(y => y.Number + \"\")", "CS1061", true)]
    [InlineData("GetPlain(Id).Then(p => Lead(p, GetPair(Id))).Map(y => y.Number + \"\")", "CS1061", false, "FOAM206")]
    [InlineData("Lead((1L, \"q\"), GetPair(Id)).Map(y => \"z\")", "CS0411")]
    [InlineData("Lead((1, 2), GetPair(Id)).Map(y => \"z\")", "CS0411")]
    public async Task Generate_Should_LeaveTheErrorToCSharp_When_TheNameOrTheTypeDoesNotFit(
        string body,
        string id,
        bool legacy = false,
        string? referencedDiagnostic = null)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(body, isReferenced, legacy).Run();

            // assert
            var errors = ReadDiagnostics(run, DiagnosticSeverity.Error);
            var authored = Assert.Single(errors[true]);
            Assert.Equal(id, authored.Id);
            Assert.All(errors[false], error => Assert.Equal(authored, error));
            var reported = await run.AnalyzeAsync();
            Assert.Equal(
                isReferenced && referencedDiagnostic is not null ? [referencedDiagnostic] : [],
                reported.Select(static issue => issue.Id));
        }
    }

    // By whether the diagnostic is in the authored code.
    private static ILookup<bool, (string Id, object Position)> ReadDiagnostics(RunResult run, DiagnosticSeverity severity)
        => run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= severity)
            .ToLookup(
                diagnostic => run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree),
                static diagnostic => (diagnostic.Id, (object)diagnostic.Location.GetMappedLineSpan().Span.Start));

    private static byte[] LibraryImage(bool legacy) => legacy ? s_legacyLibrary.Value : s_library.Value;

    private static CompilationTest Create(string body, bool isReferenced, bool legacy)
    {
        var steps = legacy
            ? LegacyFactoryFixture.Ungroup(Steps).Replace(".SExtensions;", ".Steps;", StringComparison.Ordinal)
            : Steps;
        var test = new CompilationTest(
            steps
                + $$"""[Step] public partial record Caller(int Id) { private IStep<string> Execute() => {{body}}; }""",
            reference: isReferenced ? MetadataReference.CreateFromImage(LibraryImage(legacy)) : null);
        if (!isReferenced)
        {
            test.Add(legacy ? LegacyFactoryFixture.Ungroup(Library) : Library, "Library.cs");
        }
        return test;
    }
}
