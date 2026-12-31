using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A pattern or an <c>out</c> argument can declare a variable of a ref struct type, such as a span. The plan passes the
/// variables of a condition on to the branches as values with a type argument, which a ref struct cannot be. A branch
/// that reads such a variable is reported at the variable.
/// </summary>
public sealed class RefStructVariableTests
{
    private const string Library = """
        using System;
        using Foam;
        using static Foam.Flow;
        namespace Lib;
        public sealed record Busy(string Text);
        public static partial class S
        {
            [Step] public partial record GetName(int Id) { private string Execute() => "g" + Id; }
            [Step] public partial record FindName(int Id) { private string? Execute() => Id > 0 ? "n" + Id : null; }
            [Step] public partial record Count(int Id) { private int Execute() => Id; }
            [Step] public partial record Show(string Text) { private string Execute() => Text; }
            [Step] public partial record Fail(int Id) { private Result<string> Execute() => Id > 0 ? Ok("f") : Error(new Busy("busy")); }
        }
        public static class Data
        {
            public static bool Cut(string value, out ReadOnlySpan<char> part) { part = value.AsSpan(1); return part.Length > 1; }
        }
        public static partial class S
        {
            [Step] public partial record GetBox(int Id) { private Box Execute() => new(Id); }
        }
        public sealed record Box(int Size)
        {
            public ReadOnlySpan<char> Raw() => ("raw" + Size).AsSpan();
            public string Text() => "text" + Size;
        }
        // C# finds these methods until the factory of GetBox is generated.
        public static class BoxExtensions
        {
            public static string Raw(this Box box) => "e";
            public static ReadOnlySpan<char> Text(this Box box) => "e".AsSpan();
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
    [InlineData(
        "FindName(Id).Then(s => (s ?? \"z\").AsSpan() switch { var t when t.Length > 1 => Show(t.ToString()), _ => Show(\"y\") })",
        "ReadOnlySpan<char>")]
    [InlineData(
        "FindName(Id).Then(s => (s ?? \"z\").AsSpan() switch { ['n', ..] t => Show(t.ToString()), _ => Show(\"y\") })",
        "ReadOnlySpan<char>")]
    [InlineData(
        "FindName(Id).Then(s => (s ?? \"z\").AsSpan() switch { ['n', .. var t] => Show(t.ToString()), _ => Show(\"y\") })",
        "ReadOnlySpan<char>")]
    [InlineData(
        "FindName(Id).Then(s => (s ?? \"z\").AsSpan() is ['n', ..] t ? Show(t.ToString()) : Show(\"y\"))",
        "ReadOnlySpan<char>")]
    [InlineData(
        "FindName(Id).Then(s => (s ?? \"z\").AsSpan() is var t && t.Length > 1 ? Show(t.ToString()) : Show(\"y\"))",
        "ReadOnlySpan<char>")]
    [InlineData(
        "\"n5\".AsSpan() switch { var t when t.Length > Id => Show(t.ToString()), _ => Show(\"y\") }",
        "ReadOnlySpan<char>")]
    [InlineData("\"n5\".AsSpan() is ['n', .. var t] ? Show(t.ToString()) : Show(\"y\")", "ReadOnlySpan<char>")]
    [InlineData(
        "FindName(Id).Then(s => Id switch { 5 when (s ?? \"z\").AsSpan() is var t && t.Length > 1 => Show(t.ToString()), _ => Show(\"y\") })",
        "ReadOnlySpan<char>")]
    [InlineData(
        "FindName(Id).Then(s => (s ?? \"z\").AsSpan() switch { var t when t.Length > 1 => Ok(t.ToString()), _ => Ok(\"y\") })",
        "ReadOnlySpan<char>")]
    [InlineData(
        "FindName(Id).Then(s => (s ?? \"z\").AsSpan() switch { var t when t.Length > 1 => Count(t.Length).Map(c => \"c\" + c), _ => Show(\"y\") })",
        "ReadOnlySpan<char>")]
    [InlineData("new int[] { Id, 2 }.AsSpan() switch { [> 0, .. var t] => Show(\"\" + t[0]), _ => Show(\"y\") }", "Span<int>")]
    [InlineData("FindName(Id).Then(s => Data.Cut(s ?? \"z\", out var t) ? Show(t.ToString()) : Show(\"y\"))", "ReadOnlySpan<char>")]
    [InlineData(
        "FindName(Id).Then(s => Data.Cut(s ?? \"z\", out ReadOnlySpan<char> t) ? Show(t.ToString()) : Show(\"y\"))",
        "ReadOnlySpan<char>")]
    [InlineData(
        "\"a,b\".AsSpan().EnumerateLines() switch { var t when Id > 0 => Show(\"\" + t.Current.Length), _ => Show(\"y\") }",
        "SpanLineEnumerator")]
    [InlineData(
        "from s in GetName(Id) from r in (s.AsSpan() switch { var t when t.Length > 1 => Show(t.ToString()), _ => Show(\"y\") }) select r",
        "ReadOnlySpan<char>")]
    [InlineData(
        "Fail(Id).OrElse(e => e switch { Busy b when b.Text.AsSpan() is var t && t.Length > 1 => Show(t.ToString()), _ => Show(\"y\") })",
        "ReadOnlySpan<char>")]
    [InlineData(
        "GetBox(Id).Then(b => b.Raw() is var t && t.Length > 1 ? Show(t.ToString()) : Show(\"y\"))",
        "ReadOnlySpan<char>")]
    public void Generate_Should_ReportTheVariable_When_ABranchReadsARefStruct(string body, string type)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(body, isReferenced).Run();

            // assert
            var token = TestContext.Current.CancellationToken;
            var issue = Assert.Single(run.GeneratorDiagnostics);
            var variable = Assert.Single(
                issue.Location.SourceTree!.GetRoot(token).DescendantNodes().OfType<SingleVariableDesignationSyntax>(),
                static variable => variable.Identifier.Text == "t");
            Assert.Equal(("FOAM201", variable.Span), (issue.Id, issue.Location.SourceSpan));
            Assert.Contains($"'t' has the type '{type}'", issue.GetMessage(), StringComparison.Ordinal);
            Assert.Empty(
                run.Output.GetDiagnostics(token).Where(static item => item.Severity == DiagnosticSeverity.Error));
        }
    }

    [Fact]
    public void Generate_Should_ReportTheWholeName_When_TheVariableIsEscaped()
    {
        // act
        var run = Create("\"n5\".AsSpan() is var @class ? Show(@class.ToString()) : Show(\"y\")", isReferenced: false).Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        var text = issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken);
        Assert.Equal(("FOAM201", "@class"), (issue.Id, text.ToString(issue.Location.SourceSpan)));
    }

    // The condition itself can read the variable, because it is copied as a whole.
    [Theory]
    [InlineData("FindName(Id).Then(s => (s ?? \"z\").AsSpan() switch { var t when t.Length > 1 => Show(\"x\"), _ => Show(\"y\") })")]
    [InlineData(
        "FindName(Id).Then(s => Id switch { 5 when (s ?? \"z\").AsSpan() is var t && t.Length > 1 => Show(\"x\"), _ => Show(\"y\") })")]
    [InlineData("FindName(Id).Then(s => Data.Cut(s ?? \"z\", out var t) && t[0] == '5' ? Show(\"x\") : Show(\"y\"))")]
    [InlineData("FindName(Id).Map(s => (s ?? \"z\").AsSpan() is ['n', .. var t] ? t.ToString() : \"y\")")]
    [InlineData("GetBox(Id).Then(b => b.Text() is var t && t.Length > 1 ? Show(t.ToString()) : Show(\"y\"))")]
    // The two ways out that the message names.
    [InlineData("FindName(Id).Then(s => (s ?? \"z\") switch { var t when t.Length > 1 => Show(t), _ => Show(\"y\") })")]
    [InlineData("new int[] { Id, 2 } switch { [> 0, .. var t] => Show(\"\" + t[0]), _ => Show(\"y\") }")]
    [InlineData(
        "FindName(Id).Map(s => (s ?? \"z\").AsSpan() is ['n', .. var t] ? t.ToString() : null).Then(t => t is { } u ? Show(u) : Show(\"y\"))")]
    public async Task Generate_Should_GiveTheAuthoredValue_When_NoBranchReadsARefStruct(string body)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(body, isReferenced).Run();

            // assert
            run.AssertValid();
            var library = isReferenced ? s_library.Value : null;
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Caller", 5);
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Caller", -5);
        }
    }

    private static CompilationTest Create(string body, bool isReferenced)
    {
        var test = new CompilationTest(
            $$"""
            using System;
            using Foam;
            using Lib;
            using static Foam.Flow;
            using static Lib.SExtensions;
            namespace App;
            [Step] public partial record Caller(int Id) { private IStep<string> Execute() => {{body}}; }
            """,
            reference: isReferenced ? MetadataReference.CreateFromImage(s_library.Value) : null);
        if (!isReferenced)
        {
            test.Add(Library, "Library.cs");
        }
        return test;
    }
}
