using Foam.Analyzers.Analysis;
using Foam.Tests;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public class CopiedFileLocalTests
{
    [Theory]
    [InlineData("S.Seed(1).Map(x => new Row(x).V)", "Row", "Row")]
    [InlineData("S.Seed(1).Map(x => FH.Inc(x))", "FH", "FH")]
    [InlineData("S.Seed(FH.Inc(1))", "FH", "FH")]
    [InlineData("FH.Inc(1) > 0 ? S.Seed(1) : S.Seed(0)", "FH", "FH")]
    [InlineData("1 switch { var n when FH.Inc(n) > 0 => S.Seed(1), _ => S.Seed(0) }", "FH", "FH")]
    [InlineData("from x in S.Seed(1) let y = new Row(x).V select y", "Row", "Row")]
    [InlineData("from x in S.Seed(1) select FH.Inc(x)", "FH", "FH")]
    [InlineData("S.Seed(1).Map(x => typeof(Row) == null ? 0 : x)", "Row", "Row")]
    [InlineData("S.Seed(1).Map(x => Identity<Row>(new Row(x)).V)", "Row", "Row")]
    [InlineData("S.Seed(1).Map(x => Inc(x))", "Inc", "FH")]
    [InlineData("S.Seed(1).Map(x => ((int)x).Bump())", "Bump", "FH")]
    [InlineData(
        "S.Seed(1).Map(x => Go(x))",
        "Go",
        "FH",
        "using static FH.Inner;",
        "file static class FH { public static class Inner { public static int Go(int x) => x + 1; } }")]
    [InlineData(
        "S.Seed(1).Map(x => x.Twice)",
        "Twice",
        "FX",
        "",
        "file static class FX { extension(int v) { public int Twice => v * 2; } }")]
    [InlineData("S.Seed(1).Map(x => x + (int)A)", "A", "FE", "using static FE;", "file enum FE { A = 1 }")]
    [InlineData(
        "S.Seed(1).Map(x => x + (int)A)",
        "A",
        "FH",
        "using static FH.Inner.E;",
        "file static class FH { public static class Inner { public enum E { A = 1 } } }")]
    [InlineData(
        "S.Seed(1).Map(x => x + Constant + Field + Property)",
        "Constant",
        "FH",
        "using static FH.Inner.Deep;",
        "file static class FH { public static class Inner { public static class Deep { public const int Constant = 1; public static int Field = 2; public static int Property => 3; } } }")]
    [InlineData(
        "S.Seed(1).Map(x => x + Field)",
        "Field",
        "FH",
        "using static FH.Inner;",
        "file static class FH { public static class Inner { public static int Field = 2; } }")]
    [InlineData(
        "S.Seed(1).Map(x => x + Property)",
        "Property",
        "FH",
        "using static FH.Inner;",
        "file static class FH { public static class Inner { public static int Property => 3; } }")]
    [InlineData(
        "S.Seed(1).Map(x => Identity(new Transform(y => y + 1))(x))",
        "Transform",
        "FH",
        "using static FH.Inner;",
        "file static class FH { public static class Inner { public delegate int Transform(int value); } }")]
    [InlineData(
        "S.Seed(1).Map(x => ((int)x).Double())",
        "Double",
        "FX",
        "",
        "file static class FX { extension(int v) { public int Double() => v * 2; } }")]
    [InlineData(
        "S.Seed(1).Map(x => Go(x))",
        "Go",
        "FH",
        "using static FH.Inner;",
        "file static partial class FH { } static partial class FH { public static class Inner { public static int Go(int x) => x + 1; } }")]
    [InlineData(
        "S.Seed(1).Map(x => x.Twice)",
        "Twice",
        "FX",
        "",
        "file static partial class FX { } static partial class FX { extension(int v) { public int Twice => v * 2; } }")]
    [InlineData(
        "S.Seed(1).Map(x => x.Bump())",
        "Bump",
        "FX",
        "",
        "file static partial class FX { } static partial class FX { public static int Bump(this int v) => v + 1; }")]
    [InlineData(
        "S.Seed(1).Map(x => Go(x))",
        "Go",
        "N.M.FH",
        "using static N.M.FH.Inner;",
        "namespace N { namespace M { static partial class FH { public static partial class Inner { public static int Go(int x) => x + 1; } } } } namespace N.@M { file static partial class FH { public static partial class Inner { } } }")]
    [InlineData(
        "S.Seed(1).Map(x => Go(x))",
        "Go",
        "FX<global::System.Int32>",
        "using static FX<int>;",
        "file static partial class FX<T> { } static partial class FX { } static partial class FX<T> { public static int Go(int x) => x + 1; }")]
    [InlineData(
        "S.Seed(1).Map(x => x.Bump())",
        "Bump",
        "FX",
        "",
        "file static class FX { public static int Bump(this int v) => v + 1; }")]
    [InlineData(
        "S.Seed(1).Map(x => x.Bump())",
        "Bump",
        "FX",
        "",
        "file static class FX { extension(int v) { public int Bump() => v + 1; } }")]
    [InlineData(
        "S.Seed(1).Map(x => x.Bump())",
        "Bump",
        "FX",
        "",
        "file static partial class FX { } static partial class FX { extension(int v) { public int Bump() => v + 1; } }")]
    public void Generate_Should_ReportAtTheUse_When_ACopiedExpressionNeedsAFileLocalSymbol(
        string expression, string site, string type, string? import = null, string? declaration = null)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            {{import ?? "using static FH;"}}
            file record Row(int V);
            {{declaration ?? """
                file static class FH
                {
                    public static int Inc(int x) => x + 1;
                    public static int Bump(this int x) => x + 1;
                }
                """}}
            public static partial class S
            {
                [Step] internal partial record Seed(int Value) { private int Execute() => Value; }
            }
            [Step] internal partial record Read
            {
                private static T Identity<T>(T value) => value;
                private IStep<int> Execute() => {{expression}};
            }
            """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Equal(site, issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Contains($"file-local type 'global::{type}'", issue.GetMessage());
        Assert.DoesNotContain(run.Output.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic =>
            diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Location.SourceTree is { } tree
            && !run.Input.ContainsSyntaxTree(tree));
        Assert.Contains(run.Result.GeneratedSources, source => source.HintName == "Foam.RejectedPlan.Read.0.g.cs");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_RefreshThePlan_When_AReferencedTypeChangesFileLocality(bool initiallyFileLocal)
    {
        // arrange
        const string source = """
            using Foam;
            FILE record Row(int V);
            public static partial class S
            {
                [Step] internal partial record Seed(int Value) { private int Execute() => Value; }
            }
            [Step] internal partial record Read
            {
                private IStep<int> Execute() => S.Seed(1).Map(x => new Row(x).V);
            }
            """;
        var test = new CompilationTest(source.Replace("FILE", initiallyFileLocal ? "file    " : "internal"));
        var before = test.Run();

        // act
        test.Replace("Steps.cs", source.Replace("FILE", initiallyFileLocal ? "internal" : "file    "));
        var after = test.Run();

        // assert
        (initiallyFileLocal ? after : before).AssertValid();
        Assert.Equal("FOAM222", Assert.Single((initiallyFileLocal ? before : after).GeneratorDiagnostics).Id);
    }

    [Fact]
    public void Find_Should_AllocateNothing_When_TheTreeHasNoFileLocalDeclaration()
    {
        // arrange
        var test = new CompilationTest("namespace App { internal static class C { public static int Copy(int x) => x + 1; } }");
        var tree = Assert.Single(test.Compilation.SyntaxTrees);
        var token = TestContext.Current.CancellationToken;
        var model = test.Compilation.GetSemanticModel(tree);
        var method = Assert.Single(tree.GetRoot(token).DescendantNodes().OfType<MethodDeclarationSyntax>());

        // act
        var allocated = Allocations.MeasureSmallestRound(
            () => FileLocalReferences.Find(model, method, default, token) is null,
            iterations: 16);

        // assert
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Generate_Should_KeepThePlan_When_LocalsShareNamesWithNestedFileLocalMembers()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            file static class FH
            {
                public static class Inner
                {
                    public static int Go(int x) => x + 1;
                    public static int Property => 5;
                }
            }
            public static partial class S
            {
                [Step] internal partial record Seed { private int Execute() => 1; }
            }
            [Step] internal partial record Read
            {
                private IStep<int> Execute() => S.Seed().Map((int Go) =>
                {
                    var Property = Go + 1;
                    return Property;
                });
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_KeepThePlan_When_AnInternalExtensionWinsOverAFileLocalOverload()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            file static partial class FX { }
            static partial class FX { public static int Bump(this int x, string suffix) => x + suffix.Length; }
            internal static class Extensions { public static int Bump(this int x) => x + 1; }
            public static partial class S
            {
                [Step] internal partial record Seed(int Value) { private int Execute() => Value; }
            }
            [Step] internal partial record Read
            {
                private IStep<int> Execute() => S.Seed(1).Map(x => x.Bump());
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // These plans are valid with or without the rebind because the internal overload wins.
    [Theory]
    [InlineData("file static class FX { public static int Bump(this int v, string suffix) => v + suffix.Length; }")]
    [InlineData("file static class FX { extension(int v) { public int Bump(string suffix) => v + suffix.Length; } }")]
    [InlineData("file static partial class FX { } static partial class FX { extension(int v) { public int Bump(string suffix) => v + suffix.Length; } }")]
    public void Generate_Should_KeepThePlan_When_AnInternalExtensionWinsOnAnInferredMapInput(string declaration)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            {{declaration}}
            internal static class Extensions { public static int Bump(this int x) => x + 1; }
            public static partial class S
            {
                [Step] internal partial record Seed(int Value) { private int Execute() => Value; }
            }
            [Step] internal partial record Read
            {
                private IStep<int> Execute() => S.Seed(1).Map(x => x.Bump());
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // These controls also pass before partial merging is checked: the helper is not file-local.
    [Theory]
    [InlineData("using static FX;", "file static partial class FX<T> { }", "static partial class FX { public static int Go(int x) => x + 1; }")]
    [InlineData("using static B.FX;", "namespace A { file static partial class FX { } }",
        "namespace B { internal static partial class FX { public static int Go(int x) => x + 1; } }")]
    public void Generate_Should_KeepThePlan_When_APartialHelperSharesOnlyTheFileLocalTypeName(
        string import, string fileLocal, string helper)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            {{import}}
            {{fileLocal}}
            {{helper}}
            public static partial class S
            {
                [Step] internal partial record Seed { private int Execute() => 1; }
            }
            [Step] internal partial record Read
            {
                private IStep<int> Execute() => S.Seed().Map(x => Go(x));
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // This control also passes without the file-local check: the parameter's name is not a type reference.
    [Fact]
    public void Generate_Should_KeepThePlan_When_AParameterShadowsAFileLocalType()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            file record Row(int Value);
            public static partial class S
            {
                [Step] internal partial record Seed { private int Execute() => new Row(1).Value; }
            }
            [Step] internal partial record Read
            {
                private IStep<int> Execute() => S.Seed().Map(Row => Row + 1);
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }
}
