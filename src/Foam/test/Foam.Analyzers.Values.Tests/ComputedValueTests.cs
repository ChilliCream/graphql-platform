namespace Foam.Analyzers.Tests;

public class ComputedValueTests
{
    private const string Leaf = """
        using Foam;

        [Step] public partial record A(int X) { private int Execute() => X; }
        """;

    [Theory]
    [InlineData("from x in Steps.A(1) let y = x + 2 from z in Steps.A(y) select z")]
    [InlineData("Steps.A(1).Map(x => x + 2).Then(y => Steps.A(y))")]
    public void Generate_Should_PassTheComputedValue_When_AStepFollowsALetOrMap(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{Leaf}}
            [Step] public partial record Composition { private IStep<int> Execute() => {{body}}; }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData(
        "from x in Steps.A(1) let y = x + Offset let t = (Value: y + 1, Other: x) from z in Steps.A(t.Value) select z")]
    [InlineData("from x in Steps.A(1) where Flow.Ok() let y = x + Offset from z in Steps.A(y) select z")]
    [InlineData("Steps.A(1).Map(x => x + Offset).Map(y => y * 2L).Then(z => Steps.A((int)z))")]
    [InlineData("Steps.Echo<int>(Steps.A(1)).Map(x => x + Offset).Then(y => Steps.A(y))")]
    [InlineData("Steps.Echo(Steps.A(1)).Map(x => x + Offset).Then(y => Steps.A(y))")]
    [InlineData("Steps.A(1).Then(x => Steps.A(2).Map(y => x + y).Then(z => Steps.A(z)))")]
    [InlineData("Steps.A(1).Map<int, object>(x => new { Offset }).Then(_ => Steps.A(Offset))")]
    [InlineData("Steps.A(1).Do(x => Steps.A(x).Map(y => new { y }))")]
    [InlineData("Flow.Ok((Id: Offset, Flag: true)).Then(r => Flow.Provide(Flow.Ok(r.Id), r))")]
    [InlineData("from x in Steps.A(1) let y = x + Offset select y")]
    public void Generate_Should_KeepTypesInScope_When_ComputationsAreChained(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{Leaf}}
            [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
            [Step] public partial record Composition(int Offset) { private IStep<int> Execute() => {{body}}; }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("async x => await System.Threading.Tasks.Task.FromResult(x)")]
    [InlineData("async x => x")]
    public void Generate_Should_ReportAnAuthoredDiagnostic_When_AMapProjectionIsAsync(string projection)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{Leaf}}
            [Step] public partial record Composition
            {
                private IStep<int> Execute() => Steps.A(3).Map({{projection}}).Then(t => Steps.A(t.Result));
            }
            """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", issue.Id);
        var tree = Assert.Single(run.Input.SyntaxTrees);
        var location = issue.Location.GetLineSpan();
        Assert.Equal(tree.FilePath, location.Path);
        var cancellationToken = TestContext.Current.CancellationToken;
        var sourceText = tree.GetText(cancellationToken);
        Assert.Equal(projection, sourceText.ToString(sourceText.Lines.GetTextSpan(location.Span)));
        Assert.DoesNotContain(run.Output.GetDiagnostics(cancellationToken), diagnostic =>
            diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error
            && diagnostic.Location.SourceTree is { } source && !run.Input.ContainsSyntaxTree(source));
    }

    [Theory]
    [InlineData("Steps.A(3).Map(x => H.Id(x)).Then(y => Steps.A(y))", "global::System.Int32", "y")]
    [InlineData("Steps.A(3).Map<int, long>(x => H.Id(x)).Then(y => Steps.A((int)y))", "global::System.Int64", "y")]
    [InlineData("Steps.A(3).Map(x => H.Of(x)).Then(b => Steps.A(b.Value))", "global::Box<global::System.Int32>", "b")]
    [InlineData("from x in Steps.A(3) let b = Bx.Of(x) from z in Steps.A(b.Value) select z",
        "global::Box<global::System.Int32>", "b")]
    public void Generate_Should_InferTheClosedType_When_AProjectionCallsAGenericHelper(
        string body, string type, string local)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Bx = H;
            {{Leaf}}
            public record Box<T>(T Value);
            public static class H
            {
                public static T Id<T>(T value) => value;
                public static Box<T> Of<T>(T value) => new(value);
            }
            [Step] public partial record Composition { private IStep<int> Execute() => {{body}}; }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains($"ParameterNode<{type}> Variable_{local}", run.GetSource("Foam.PlanNodes.Composition.0"));
    }

    [Fact]
    public void Generate_Should_UseTheExternAlias_When_AReboundTupleContainsAnExternAliasType()
    {
        // arrange
        var reference = new CompilationTest(
            """
            namespace LibNs;
            public record LBox<T>(T Value);
            public static class LH { public static LBox<int> OfInt(int value) => new(value); }
            """, name: "Library").Run().EmitReference().WithAliases(["Lib"]);
        const string map = "Steps.A(3).Map(x => (x, Lib::LibNs.LH.OfInt(x)))";
        var test = new CompilationTest(
            $$"""
            extern alias Lib;
            {{Leaf}}
            [Step] public partial record Composition
            {
                private IStep<int> Execute() => {{map}}.Then(t => Steps.A(t.Item2.Value));
            }
            """, reference: reference);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains("Lib::LibNs.LBox<global::System.Int32>", run.GetSource("Foam.PlanNodes.Composition.0"));
    }

    [Theory]
    [InlineData("A.cs", Leaf)]
    [InlineData("Other.cs", "using Foam; [Step] public partial record Other(int X) { private int Execute() => X; }")]
    public void Generate_Should_CacheThePlanDraft_When_AnotherLeafImplementationChanges(string path, string source)
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            [Step] public partial record Composition
            {
                private IStep<int> Execute() => from x in Steps.A(1) let y = x + 2 from z in Steps.A(y) select z;
            }
            """);
        test.Add(Leaf, "A.cs");
        if (path != "A.cs")
        {
            test.Add(source, path);
        }

        var before = test.Run();
        before.AssertValid();
        const string hint = "Foam.PlanNodes.Composition.0";

        // act
        test.Replace(path, source.Replace("=> X;", "=> X + 1;"));
        var after = test.Run();

        // assert
        after.AssertValid();
        Assert.Equal(before.GetSource(hint), after.GetSource(hint));
        var draft = Assert.Single(
            after.Result.TrackedSteps["Foam.Root.PlanNodeDraft"].SelectMany(static step => step.Outputs),
            static output =>
                output.Value is Models.PlanNodeEmissionDraftInfo draft && draft.Output.Step.Name == "Composition");
        Assert.Equal(Microsoft.CodeAnalysis.IncrementalStepRunReason.Cached, draft.Reason);
    }

    [Fact]
    public void Generate_Should_RefreshTheComputedType_When_AHelperSignatureChanges()
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{Leaf}}
            [Step] public partial record Composition
            {
                private IStep<int> Execute() => from x in Steps.A(1) let y = x + Helper.K select (int)y + x;
            }
            """);
        const string helper = "public static class Helper { public static int K => 2; }";
        const string hint = "Foam.PlanNodes.Composition.0";
        test.Add(helper, "Helper.cs");
        var before = test.Run();
        before.AssertValid();

        // act
        test.Replace("Helper.cs", helper.Replace("int K", "long K"));
        var after = test.Run();

        // assert
        after.AssertValid();
        var beforeSource = before.GetSource(hint);
        var afterSource = after.GetSource(hint);
        Assert.Contains("ParameterNode<global::System.Int32> Variable_y", beforeSource);
        Assert.Contains("ParameterNode<global::System.Int64> Variable_y", afterSource);
        Assert.Equal(test.RunFresh().GetSource(hint), afterSource);
    }

    [Fact]
    public void Generate_Should_RequireANameableValue_When_ThenConsumesAnAnonymousValue()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;

            [Step] public partial record Composition(int Id)
            {
                private IStep<int> Execute() => Flow.Ok(new { Id }).Then(r => Flow.Provide(Flow.Ok(Id), r));
            }
            """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Contains("named type or tuple", issue.GetMessage());
    }
}
