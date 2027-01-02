using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Another generator can declare the type of a pattern variable as a ref struct. Foam does not know that while it writes
/// the plan, which cannot pass such a variable to a branch, so the build fails at the authored variable.
/// </summary>
public sealed class GeneratedRefStructTests
{
    private const string Steps = """
        using Foam;
        using static Foam.Flow;

        namespace Stock;

        public sealed record Gone(int Id);
        public static partial class S
        {
            [Step] public partial record Num(int Id) { private string Execute() => "n" + Id; }
            [Step] public partial record Load(int Id) { private int Execute() => Id; }
            [Step] public partial record Lose(int Id) { private Result<string> Execute() => Error(new Gone(Id)); }
        }
        """;

    private const string Generated = """
        namespace App;

        public ref struct Part { public int X => 4; }
        public ref struct Part<T> { public int X => 5; }
        public ref struct Pair
        {
            public int X => 3;
            public Part First => new();
            public void Deconstruct(out Part first, out int second) { first = new(); second = 2; }
        }
        public struct Plain { public int X => 6; }
        """;

    [Theory]
    [InlineData("Get.Part() is Part t ? Num(t.X) : Num(0)", "Part")]
    [InlineData("Get.Part() is Part { X: > 1 } t ? Num(t.X) : Num(0)", "Part")]
    [InlineData("Get.Part() is global::App.Part t ? Num(t.X) : Num(0)", "Part")]
    [InlineData("Get.Generic() is Part<int> t ? Num(t.X) : Num(0)", "Part<int>")]
    [InlineData("Get.Pair() is Pair { First: Part t } ? Num(t.X) : Num(0)", "Part")]
    [InlineData("Get.Pair() is Pair (Part t, _) ? Num(t.X) : Num(0)", "Part")]
    [InlineData("Id > 0 && Get.Part() is Part t ? Num(t.X) : Num(0)", "Part")]
    [InlineData("Get.Part() switch { Part t when t.X > 1 => Num(t.X), _ => Num(0) }", "Part")]
    [InlineData("Id switch { 5 when Get.Part() is Part t => Num(t.X), _ => Num(0) }", "Part")]
    [InlineData("Load(Id).Then(i => Get.Part() is Part t ? Num(t.X + i) : Num(0))", "Part")]
    [InlineData("from i in Load(Id) from r in Get.Part() is Part t ? Num(t.X) : Num(0) select r", "Part")]
    [InlineData("Lose(Id).OrElse(e => e switch { Gone when Get.Part() is Part t => Num(t.X), _ => Num(0) })", "Part")]
    // Only the condition reads the first variable.
    [InlineData("Get.Part() is Part u && u.X > 9 ? Num(1) : (Get.Part() is Part t ? Num(t.X) : Num(0))", "Part")]
    [InlineData("Get.Part() is Part @t ? Num(@t.X) : Num(0)", "Part")]
    public async Task Analyze_Should_ReportTheVariable_When_ABranchReadsAGeneratedRefStruct(string plan, string type)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var (run, _) = Run(plan, isReferenced);

            // assert
            var token = TestContext.Current.CancellationToken;
            Assert.Empty(run.GeneratorDiagnostics);
            var issue = Assert.Single(await run.AnalyzeAsync());
            var variable = Assert.Single(
                issue.Location.SourceTree!.GetRoot(token).DescendantNodes().OfType<SingleVariableDesignationSyntax>(),
                static variable => variable.Identifier.ValueText == "t");
            Assert.Equal(
                ("FOAM206", DiagnosticSeverity.Error, variable.Span),
                (issue.Id, issue.Severity, issue.Location.SourceSpan));
            Assert.Equal(
                $"'global::App.Run' cannot compose the branch that reads '{variable}'. '{variable}' has the type "
                    + $"'App.{type}'. Foam did not see this ref struct before the generated code existed, and a branch "
                    + "cannot take one. Compute what the branch needs with 'Map' first, and cast the result to its type. "
                    + "See "
                    + "https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam "
                    + "package.",
                issue.GetMessage());
        }
    }

    [Theory]
    [InlineData("Get.Part() is Part t ? Num(Id) : Num(0)")]
    [InlineData("Get.Part() is Part t && t.X > 1 ? Num(Id) : Num(0)")]
    [InlineData(
        "from i in Load(Id) where Get.Part() is Part t && t.X > 1 ? Ok() : Error(new Gone(i)) from r in Num(i) select r")]
    [InlineData("Load(Id).Map(i => Get.Part() is Part t ? \"a\" + t.X : \"b\")")]
    // What the message recommends.
    [InlineData("Load(Id).Map(i => (int)(Get.Part() is Part t ? t.X : i)).Then(x => Num(x))")]
    [InlineData("Get.Plain() is Plain t ? Num(t.X) : Num(0)")]
    public async Task Run_Should_GiveTheValueOfCSharp_When_NoBranchReadsAGeneratedRefStruct(string plan)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var (run, library) = Run(plan, isReferenced);

            // assert
            run.AssertValid();
            Assert.Empty(await run.AnalyzeAsync());
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Run", 5);
        }
    }

    [Fact]
    public async Task Analyze_Should_StaySilent_When_CSharpReportsAnErrorBeforeTheVariable()
    {
        // act
        var (run, _) = Run("Missing && Get.Part() is Part t ? Num(t.X) : Num(0)", isReferenced: false);

        // assert
        Assert.DoesNotContain(await run.AnalyzeAsync(), static issue => issue.Id == "FOAM206");
    }

    private static (RunResult Run, byte[]? Library) Run(string plan, bool isReferenced)
    {
        var token = TestContext.Current.CancellationToken;
        byte[]? library = null;
        if (isReferenced)
        {
            using var image = new MemoryStream();
            Assert.True(new CompilationTest(Steps, "Stock").Run().Output.Emit(image, cancellationToken: token).Success);
            library = image.ToArray();
        }
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Stock;
            using static Foam.Flow;
            using static Stock.SExtensions;

            namespace App;

            public static class Get
            {
                public static Part Part() => new();
                public static Part<int> Generic() => new();
                public static Pair Pair() => new();
                public static Plain Plain() => new();
            }
            [Step] public sealed partial record Run(int Id)
            {
                private IStep<string> Execute() => {{plan}};
            }
            """,
            reference: library is null ? null : MetadataReference.CreateFromImage(library));
        if (library is null)
        {
            test.Add(Steps, "Stock.cs");
        }

        // C# reports the missing types until the other generator adds them.
        var run = test.Run(allowAuthoredErrors: true);
        run = run with
        {
            Output = run.Output.AddSyntaxTrees(
                CSharpSyntaxTree.ParseText(
                    Generated,
                    (CSharpParseOptions)run.Output.SyntaxTrees[0].Options,
                    "Generated.cs",
                    cancellationToken: token))
        };
        return (run, library);
    }
}
