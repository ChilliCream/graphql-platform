using Foam.Analyzers.Analysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public class FileLocalScopeTests
{
    [Theory]
    [InlineData("using R = Row;", "new R(x).Value", "R", "Row")]
    [InlineData("using L = System.Collections.Generic.List<Row>;", "new L().Count + x", "L", "Row")]
    [InlineData("using static Helpers;", "Inc(x)", "Inc", "Helpers")]
    [InlineData("using RowArray = Row[];", "default(RowArray) is null ? x : 0", "RowArray", "Row")]
    [InlineData("using Pair = (int Count, Row Item);", "default(Pair).Count + x", "Pair", "Row")]
    [InlineData("using static Helper<Row>;", "Zero() + x", "Zero", "Row")]
    public void Generate_Should_KeepOtherCompositionsCompiling_When_AUsingNamesAFileLocalType(
        string directive,
        string expression,
        string site,
        string type)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            {{directive}}
            file record Row(int Value);
            file static class Helpers { public static int Inc(int value) => value + 1; }
            internal static class Helper<T> { public static int Zero() => 0; }
            public static partial class S
            {
                [Step] internal partial record Seed(int Value) { private int Execute() => Value; }
            }
            [Step] internal partial record Good
            {
                private IStep<int> Execute() => S.Seed(1).Map(Inc => Inc + 1);
            }
            [Step] internal partial record Bad
            {
                private IStep<int> Execute() => S.Seed(1).Map(x => {{expression}});
            }
            """);

        // act
        var run = test.Run();

        // assert
        AssertUnavailable(run, site, type);
        var good = run.GetSource("Foam.PlanNodes.Good.0");
        Assert.DoesNotContain(directive, good);
    }

    [Fact]
    public void Generate_Should_KeepOtherCompositionsCompiling_When_AnInnerUsingNamesAFileLocalAlias()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using R = Row;
            file record Row(int Value);
            namespace App
            {
                using L = System.Collections.Generic.List<R>;
                public static partial class S
                {
                    [Step] public partial record Seed(int Value) { private int Execute() => Value; }
                }
                [Step] public partial record Good { private IStep<int> Execute() => S.Seed(1).Map(x => x + 1); }
                [Step] public partial record Bad { private IStep<int> Execute() => S.Seed(1).Map(x => new L().Count + x); }
            }
            """);

        // act
        var run = test.Run();

        // assert
        AssertUnavailable(run, "L", "Row");
        var good = run.GetSource("Foam.PlanNodes.App.Good.0");
        Assert.DoesNotContain("using R = Row;", good);
        Assert.DoesNotContain("using L =", good);
    }

    // Guard: an enclosing alias with the same name does not change the bound target of the inner using.
    [Fact]
    public void Generate_Should_KeepTheInnerUsing_When_ATypeShadowsTheOuterFileLocalAlias()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using R = Row;
            file record Row(int Value);
            namespace App
            {
                using L = System.Collections.Generic.List<R>;
                internal record R(int Value);
                public static partial class S
                {
                    [Step] public partial record Seed(int Value) { private int Execute() => Value; }
                }
                [Step] public partial record Good { private IStep<int> Execute() => S.Seed(1).Map(x => new L().Count + x); }
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains("using L = System.Collections.Generic.List<R>;", run.GetSource("Foam.PlanNodes.App.Good.0"));
    }

    [Theory]
    [InlineData("S.Seed(1).Map(t => t.A.Bump())", "(int A, int B)", "(Value, 0)")]
    [InlineData("S.Seed(1).Map(s => s?.A.Bump() ?? 0)", "Box?", "new Box(Value)")]
    [InlineData("from x in S.Seed(1) select x.Bump()", "int", "Value")]
    [InlineData("from x in S.Seed(1) let y = x select y.Bump()", "int", "Value")]
    [InlineData("S.Seed(1).Then(x => S.Echo(x.Bump()))", "int", "Value")]
    public void Generate_Should_ReportAtTheExtensionName_When_AReceiverDependsOnLinkedInput(
        string expression,
        string input,
        string value)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            internal record Box(int A);
            file static class Extensions { public static int Bump(this int x) => x + 1; }
            public static partial class S
            {
                [Step] internal partial record Seed(int Value) { private {{input}} Execute() => {{value}}; }
                [Step] internal partial record Echo(int Value) { private int Execute() => Value; }
            }
            [Step] internal partial record Read { private IStep<int> Execute() => {{expression}}; }
            """);

        // act
        var run = test.Run();

        // assert
        AssertUnavailable(run, "Bump", "Extensions");
    }

    // Guard: current master already catches the explicit Map body via the copied-reference walk.
    [Fact]
    public void Generate_Should_ReportAtTheTypeName_When_AnExplicitMapCopiesAFileLocalConstruction()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            file record Local(int Value);
            public static partial class S
            {
                [Step] internal partial record Seed(int Value) { private int Execute() => Value; }
            }
            [Step] internal partial record Read
            {
                private IStep<object> Execute() => S.Seed(1).Map<int, object>(x => new Local(x));
            }
            """);

        // act
        var run = test.Run();

        // assert
        AssertUnavailable(run, "Local", "Local");
    }

    [Theory]
    [InlineData(
        "from x in S.Seed(1) from y in new Library.Load(x) select x + y",
        "private record Oops;",
        "",
        "Library.Load.Oops")]
    [InlineData("S.Seed(1).Then(x => new Library.Load(x))", "private record Oops;", "", "Library.Load.Oops")]
    [InlineData("S.Seed(1).Then(Load)", "private record Oops;", "", "Library.Reads.Load.Oops", true)]
    [InlineData("new Library.Load(1)", "", "internal record Oops;", "Library.Oops")]
    public void Generate_Should_NameTheError_When_AnImportedStepExposesAnInaccessibleError(
        string expression,
        string nested,
        string topLevel,
        string error,
        bool methodGroup = false)
    {
        // arrange: a legacy producer could expose errors that the current generator rejects.
        var producer = new CompilationTest(
            $$"""
            using Foam;
            namespace Library;
            {{topLevel}}
            {{(methodGroup ? "public static partial class Reads {" : "")}}
            {{(methodGroup ? "[Step, StepContract(typeof(Oops))]" : "[StepContract(typeof(Oops))]")}}
            public record Load(int Value) : IStep<int>
            {
                {{nested}}

                private static readonly Plan<Load, int> s_plan = new(
                    PlanNode.LeafAsync<Load, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private System.Threading.Tasks.ValueTask<Result<int>> Execute(StepContext context)
                    => new(Value > 0 ? Flow.Ok(Value) : Flow.Error(new Oops()));
            }
            {{(methodGroup ? """
            }
            public static class ReadsExtensions
            {
                extension(Reads)
                {
                    [StepFactory] public static Reads.Load Load(int value) => new(value);
                }
            }
            """ : "")}}
            """,
            "Producer");
        var test = new CompilationTest(
            $$"""
            using Foam;
            {{(methodGroup ? "using static Library.ReadsExtensions;" : "")}}
            public static partial class S
            {
                [Step] internal partial record Seed(int Value) { private int Execute() => Value; }
            }
            [Step] internal partial record Read { private IStep<int> Execute() => {{expression}}; }
            """,
            reference: producer.Run().EmitReference());

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Contains($"inaccessible type 'global::{error}'", issue.GetMessage());
    }

    // Guards: the internal overload or instance method already wins without the file-local check.
    [Theory]
    [InlineData("S.Seed(1).Map(t => t.A.Bump(1))", "Box")]
    [InlineData("S.Seed(1).Map(t => t?.A.Bump(1) ?? 0)", "Box?")]
    [InlineData("from t in S.Seed(1) let u = t select u.A.Bump(1)", "Box")]
    [InlineData("S.Seed(1).Then(t => S.Echo(t.Bump(1).A))", "Box")]
    public void Generate_Should_KeepThePlan_When_ACompetingOverloadWins(string expression, string input)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            internal record Box(int A) { public Box Bump(int value) => new(A + value); }
            internal static class Normal { public static int Bump(this int x, int value) => x + value; }
            file static class Local
            {
                public static int Bump(this int x, long value) => x + (int)value;
                public static Box Bump(this Box x, int value) => new(x.A * value);
            }
            public static partial class S
            {
                [Step] internal partial record Seed(int Value) { private {{input}} Execute() => new Box(Value); }
                [Step] internal partial record Echo(int Value) { private int Execute() => Value; }
            }
            [Step] internal partial record Read { private IStep<int> Execute() => {{expression}}; }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // Guard: a same-named type elsewhere does not make this alias file-local.
    [Fact]
    public void Generate_Should_KeepTheAlias_When_ItsTargetIsNotTheFileLocalHomonym()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            namespace App
            {
                using R = Other.Row;
                file record Row(int Value);
                public static partial class S
                {
                    [Step] internal partial record Seed(int Value) { private int Execute() => Value; }
                }
                [Step] internal partial record Read
                {
                    private IStep<int> Execute() => S.Seed(1).Map(x => new R(x).Value);
                }
            }
            namespace Other { internal record Row(int Value); }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains("using R = Other.Row;", run.GetSource("Foam.PlanNodes.App.Read.0"));
    }

    [Fact]
    public void Generate_Should_MatchAFreshRun_When_AUsingTargetChangesFileLocality()
    {
        // arrange
        const string source = """
            using Foam;
            using R = Row;
            VISIBILITY record Row(int Value);
            public static partial class S
            {
                [Step] internal partial record Seed(int Value) { private int Execute() => Value; }
            }
            [Step] internal partial record Good { private IStep<int> Execute() => S.Seed(1).Map(x => x + 1); }
            [Step] internal partial record Read { private IStep<int> Execute() => S.Seed(1).Map(x => new R(x).Value); }
            """;
        var test = new CompilationTest(source.Replace("VISIBILITY", "internal"));
        test.Run().AssertValid();

        // act
        foreach (var visibility in new[] { "file", "internal", "file" })
        {
            test.Replace("Steps.cs", source.Replace("VISIBILITY", visibility));
            var incremental = test.Run();
            var fresh = test.RunFresh();

            // assert
            Assert.Equal(
                fresh.GeneratorDiagnostics.Select(d => d.ToString()),
                incremental.GeneratorDiagnostics.Select(d => d.ToString()));
            Assert.Equal(
                fresh
                    .Result.GeneratedSources.Select(s => (s.HintName, s.SourceText.ToString()))
                    .OrderBy(s => s.HintName),
                incremental
                    .Result.GeneratedSources.Select(s => (s.HintName, s.SourceText.ToString()))
                    .OrderBy(s => s.HintName));
            if (visibility == "file")
            {
                AssertUnavailable(incremental, "R", "Row");
            }
            else
            {
                incremental.AssertValid();
            }
        }
    }

    [Theory]
    [InlineData("S.Seed(1).Map(x => Pick(x))", "int", "long", "Helpers")]
    [InlineData("S.Seed(1).Then(x => S.Echo(Pick(x)))", "int", "long", "Helpers")]
    [InlineData("from x in S.Seed(1) select Pick(x)", "int", "long", "Helpers")]
    [InlineData("S.Seed(1).Map(x => Pick(x + 0))", "int", "long", "Helpers")]
    [InlineData("S.Seed(1).Map(x => Pick(x))", "long", "int", "Actual")]
    [InlineData("S.Seed(1).Map(x => Pick(x))", "short", "long", "Actual")]
    [InlineData("S.Seed(1).Map(x => { var y = x; return Pick(x, y); })", "int", "long", "Helpers", true)]
    [InlineData(
        "S.Seed(1).Then(x => S.Seed(2).Map(y => { var z = y; return Pick(x, z); }))",
        "int",
        "long",
        "Helpers",
        true)]
    public void Generate_Should_RejectAnOmittedStaticImport_OnlyWhenItsOverloadWins(
        string expression,
        string localParameter,
        string accessibleParameter,
        string authoredOwner,
        bool twoArguments = false)
    {
        // arrange
        var accessibleOther = twoArguments ? $", {accessibleParameter} other" : "";
        var localOther = twoArguments ? $", {localParameter} other" : "";
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Actual;
            using static Helpers;
            internal static class Actual { public static int Pick({{accessibleParameter}} value{{accessibleOther}}) => 10; }
            file static class Helpers { public static int Pick({{localParameter}} value{{localOther}}) => 20; }
            public static partial class S
            {
                [Step] internal partial record Seed(int Value) { private int Execute() => Value; }
                [Step] internal partial record Echo(int Value) { private int Execute() => Value; }
            }
            [Step] internal partial record Read { private IStep<int> Execute() => {{expression}}; }
            """);

        // act
        var run = test.Run();

        // assert
        var token = TestContext.Current.CancellationToken;
        var authored = Assert.Single(run.Input.SyntaxTrees);
        Assert.Equal(authoredOwner, GetPickOwner(authored));
        if (authoredOwner == "Helpers")
        {
            AssertUnavailable(run, "Pick", "Helpers");
            return;
        }

        run.AssertValid();
        var generated = Assert.Single(
            run.Output.SyntaxTrees,
            tree => tree.FilePath.EndsWith("Foam.PlanNodes.Read.0.g.cs", StringComparison.Ordinal));
        Assert.Equal(authoredOwner, GetPickOwner(generated));

        string GetPickOwner(SyntaxTree tree)
        {
            var call = Assert.Single(
                tree.GetRoot(token).DescendantNodes().OfType<InvocationExpressionSyntax>(),
                call => call.Expression is IdentifierNameSyntax { Identifier.ValueText: "Pick" });
            var method =
                Assert.IsType<IMethodSymbol>(
                    run.Output.GetSemanticModel(tree).GetSymbolInfo(call, token).Symbol,
                    exactMatch: false);
            return method.ContainingType.Name;
        }
    }

    [Fact]
    public void Find_Should_ReportAnOmittedStaticCandidate_When_TheInputTypeIsUnavailable()
    {
        // arrange
        var test = new CompilationTest(
            """
            using static Actual;
            using static Helpers;
            internal static class Actual { public static int Pick(long value) => 10; }
            file static class Helpers { public static int Pick(int value) => 20; }
            internal static class Read { internal static int Execute() => Pick(Missing); }
            """);
        var token = TestContext.Current.CancellationToken;
        var tree = Assert.Single(test.Compilation.SyntaxTrees);
        var model = test.Compilation.GetSemanticModel(tree);
        var method = Assert.Single(
            tree.GetRoot(token).DescendantNodes().OfType<MethodDeclarationSyntax>(),
            method => method.Identifier.ValueText == "Execute");

        // act
        var reference = FileLocalReferences.Find(model, method, default, token);

        // assert
        Assert.True(reference.HasValue);
        Assert.Equal("Pick", reference.Value.Site.Identifier.ValueText);
        Assert.Equal("Helpers", reference.Value.Type.Name);
    }

    [Fact]
    public void Generate_Should_KeepTheAuthoredBinding_When_AStaticImportWouldRebindToAHomonym()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Helpers;
            file static class Helpers { }
            public static partial class S
            {
                [Step] public partial record Seed(int Value) { private int Execute() => Value; }
            }
            [Step] public partial record Read { private IStep<int> Execute() => S.Seed(1).Map(x => Pick(x)); }
            """);
        test.Add(
            """
            global using static Actual;
            internal static class Actual { public static int Pick(long value) => 10; }
            internal static class Helpers { public static int Pick(int value) => 20; }
            """,
            "Other.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var tree = Assert.Single(
            run.Output.SyntaxTrees,
            tree => tree.FilePath.EndsWith("Foam.PlanNodes.Read.0.g.cs", StringComparison.Ordinal));
        var token = TestContext.Current.CancellationToken;
        var call = Assert.Single(
            tree.GetRoot(token).DescendantNodes().OfType<InvocationExpressionSyntax>(),
            call => call.Expression is IdentifierNameSyntax { Identifier.ValueText: "Pick" });
        var method =
            Assert.IsType<IMethodSymbol>(
                run.Output.GetSemanticModel(tree).GetSymbolInfo(call, token).Symbol,
                exactMatch: false);
        Assert.Equal("Actual", method.ContainingType.Name);
    }

    private static void AssertUnavailable(RunResult run, string site, string type)
    {
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(site, issue.Location.SourceTree!.GetText(token).ToString(issue.Location.SourceSpan));
        Assert.Contains($"file-local type 'global::{type}'", issue.GetMessage());
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(token),
            diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error
                && diagnostic.Location.SourceTree is { } tree
                && !run.Input.ContainsSyntaxTree(tree));
    }
}
