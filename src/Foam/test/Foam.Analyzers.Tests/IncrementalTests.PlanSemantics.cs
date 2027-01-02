using System.Globalization;
using System.Text.Json;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class IncrementalTests
{
    private const string Caller = """
        using Foam;
        namespace Api;
        [Step] public sealed partial record Read(int Id)
        {
            private IStep<int> Execute() => S.Leaf(Id);
        }
        """;

    private const string SyncLeaf = """
        using Foam;
        namespace Api;
        public static partial class S
        {
            [Step] public sealed partial record Leaf(int Id)
            {
                private Result<int> Execute() => Flow.Ok(Id);
            }
        }
        """;

    private const string CompositionLeaf = """
        using Foam;
        namespace Api;
        public static partial class S
        {
            [Step] public sealed partial record Leaf(int Id)
            {
                private IStep<int> Execute() => Flow.Ok(Id);
            }
        }
        """;

    private const string Switch = " switch { 0 => S.Leaf(0), var value => S.Leaf((int)value) }";

    [Theory]
    [InlineData(SyncLeaf, CompositionLeaf)]
    [InlineData(CompositionLeaf, SyncLeaf)]
    public async Task Generate_Should_RereadPlanSemantics_When_ASeparateCalleeChangesKind(string before, string after)
    {
        // arrange
        var test = StartWithCallee(before);

        // act
        test.Replace("Leaf.cs", after);
        var run = test.Run();

        // assert
        run.AssertValid();
        AssertPlanReread(run);
        await AssertFreshParity(test, run);
    }

    [Fact]
    public async Task Generate_Should_RereadPlanSemantics_When_ASeparateCalleeBecomesAsynchronous()
    {
        // arrange
        var test = StartWithCallee(SyncLeaf);
        var asyncLeaf = SyncLeaf.Replace("Result<int> Execute() => Flow.Ok(Id)",
            "async System.Threading.Tasks.ValueTask<Result<int>> Execute() => "
            + "Flow.Ok(await System.Threading.Tasks.ValueTask.FromResult(Id))");

        // act
        test.Replace("Leaf.cs", asyncLeaf);
        var run = test.Run();

        // assert
        run.AssertValid();
        AssertPlanReread(run);
        await AssertFreshParity(test, run);
    }

    [Fact]
    public async Task Generate_Should_RereadPlanSemantics_When_ASeparateCalleeChangesInputArity()
    {
        // arrange
        var test = StartWithCallee(SyncLeaf);

        // act
        test.Replace("Leaf.cs", SyncLeaf.Replace("int Id", "int Id, int Offset = 0"));
        var run = test.Run();

        // assert
        run.AssertValid();
        AssertPlanReread(run);
        await AssertFreshParity(test, run);
    }

    [Fact]
    public async Task Generate_Should_RereadPlanSemantics_When_ASeparateCalleeChangesInputType()
    {
        // arrange
        var test = StartWithCallee(SyncLeaf);

        // act
        test.Replace("Leaf.cs", SyncLeaf.Replace("int Id", "long Id").Replace("Flow.Ok(Id)", "Flow.Ok((int)Id)"));
        var run = test.Run();

        // assert
        run.AssertValid();
        AssertPlanReread(run);
        await AssertFreshParity(test, run);
    }

    [Fact]
    public async Task Generate_Should_RereadPlanSemantics_When_ACompositionFileAliasChanges()
    {
        // arrange
        var caller = Caller.Replace("S.Leaf(Id)", "((Payload)Id)" + Switch);
        var test = StartWithCallee(SyncLeaf, "using Payload = System.Int32;\n" + caller);

        // act
        test.Replace("Steps.cs", "using Payload = System.Int64;\n" + caller);
        var run = test.Run();

        // assert
        run.AssertValid();
        AssertPlanReread(run);
        await AssertFreshParity(test, run);
    }

    [Fact]
    public async Task Generate_Should_RereadPlanSemantics_When_AnAliasInAnotherFileChanges()
    {
        // arrange
        var test = new CompilationTest(Caller.Replace("S.Leaf(Id)", "((Payload)Id)" + Switch));
        test.Add(SyncLeaf, "Leaf.cs");
        test.Add("global using Payload = System.Int32;", "Imports.cs");
        var before = test.Run();
        before.AssertValid();

        // act
        test.Replace("Imports.cs", "global using Payload = System.Int64;");
        var run = test.Run();

        // assert
        run.AssertValid();
        AssertPlanReread(run);
        Assert.NotEqual(before.GetSource("Foam.PlanNodes.Api.Read.0"), run.GetSource("Foam.PlanNodes.Api.Read.0"));
        await AssertFreshParity(test, run);
    }

    [Fact]
    public async Task Generate_Should_RereadPlanSemantics_When_AReferenceChanges()
    {
        // arrange
        const string values = "namespace Lib; public static class Values { public static int Get() => 1; }";
        var oldReference = new CompilationTest(values, "Library").Run().EmitReference();
        var newReference = new CompilationTest(values.Replace("int Get", "long Get"), "Library").Run().EmitReference();
        var test = new CompilationTest(
            Caller.Replace("S.Leaf(Id)", "Lib.Values.Get()" + Switch),
            reference: oldReference);
        test.Add(SyncLeaf, "Leaf.cs");
        var before = test.Run();
        before.AssertValid();

        // act
        test.ReplaceReference(oldReference, newReference);
        var run = test.Run();

        // assert
        run.AssertValid();
        AssertPlanReread(run);
        Assert.NotEqual(before.GetSource("Foam.PlanNodes.Api.Read.0"), run.GetSource("Foam.PlanNodes.Api.Read.0"));
        await AssertFreshParity(test, run);
    }

    [Fact]
    public async Task Generate_Should_RereadPlanSemantics_When_AnUnknownCalleeIsDeclared()
    {
        // arrange
        var test = new CompilationTest(Caller);
        Assert.NotEmpty(test.Run().GeneratorDiagnostics);

        // act
        test.Add(SyncLeaf, "Leaf.cs");
        var run = test.Run();

        // assert
        run.AssertValid();
        AssertPlanReread(run);
        await AssertFreshParity(test, run);
    }

    [Fact]
    public async Task Generate_Should_RereadPlanSemantics_When_ASeparateCalleeIsRemoved()
    {
        // arrange
        var test = StartWithCallee(SyncLeaf);

        // act
        test.Remove("Leaf.cs");
        var run = test.Run();

        // assert
        Assert.NotEmpty(run.GeneratorDiagnostics);
        AssertPlanReread(run);
        await AssertFreshParity(test, run);
    }

    [Theory]
    [InlineData(
        "(int Id) { private Result<int> Execute() => Flow.Ok(Id)",
        "(int Key) { private Result<int> Execute() => Flow.Ok(Key)")]
    [InlineData("(int Id)", "(int Id, int Offset = 0)")]
    [InlineData("record Missing;", "record Missing : IFault;")]
    public async Task Generate_Should_KeepTheCaller_When_AnEditChangesNothingItsCodeUses(string before, string after)
    {
        // arrange
        const string leaf = """
            using Foam;
            namespace Api;
            public interface IFault;
            public sealed record Missing;
            public static partial class S
            {
                [Step] public sealed partial record Leaf(int Id) { private Result<int> Execute() => Flow.Ok(Id); }
            }
            """;
        const string plan =
            "Leaf(Id).Then(x => x > 0 ? Flow.Ok(x) : Flow.Error(new Missing()))"
            + ".OrElse(error => error switch { Missing => Flow.Ok(0), _ => error })";
        var test = StartWithCallee(leaf, Caller.Replace("Leaf(Id)", plan));

        // act
        test.Replace("Leaf.cs", leaf.Replace(before, after));
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(0, run.Count("Foam.Root", IncrementalStepRunReason.Modified));
        Assert.Equal(0, run.Count("Foam.Root.PlanNodeSemantics", IncrementalStepRunReason.Modified));
        await AssertFreshParity(test, run);
    }

    [Fact]
    public async Task Generate_Should_RefreshTheCaller_When_AWrapperValueStepChangesResultType()
    {
        // arrange
        var reference = new CompilationTest(
            """
            using Foam;
            namespace Library;

            public static class Wrappers
            {
                [Step, StepContract([])]
                public sealed record PassFirst<T>(IStep<T> Next, IStep<int> Label) : IStep<T>
                {
                    IPlan<T> IStep<T>.Plan => Next.Plan;
                }
            }

            public static class WrappersExtensions
            {
                extension(Wrappers)
                {
                    [StepFactory]
                    public static Wrappers.PassFirst<T> PassFirst<T>(IStep<T> next, IStep<int> label)
                        => new(next, label);
                }
            }
            """,
            "Library").Run().EmitReference();
        var test = new CompilationTest(
            """
            using Foam;
            using Library;
            namespace Api;
            [Step] public sealed partial record Read(int Id)
            {
                private IStep<string> Execute()
                    => Wrappers.PassFirst(S.Leaf(Id), Flow.Ok(Id)).Map(value => value.ToString());
            }
            """,
            reference: reference);
        test.Add(SyncLeaf, "Leaf.cs");
        test.Add("public static class Unrelated { public static int Read() => 1; }", "Unrelated.cs");
        test.Run().AssertValid();

        // act
        test.Replace("Leaf.cs", SyncLeaf.Replace("Result<int>", "Result<string>").Replace("Ok(Id)", "Ok(\"value\")"));
        var changed = test.Run();
        test.Replace("Unrelated.cs", "public static class Unrelated { public static int Read() => 2; }");
        var unrelated = test.Run();

        // assert
        changed.AssertValid();
        unrelated.AssertValid();
        Assert.Equal(1, changed.Count("Foam.Root.PlanNodeDraft", IncrementalStepRunReason.Modified));
        Assert.Equal(1, unrelated.Count("Foam.Root.PlanNodeSemantics", IncrementalStepRunReason.Cached));
        Assert.Equal(1, unrelated.Count("Foam.Root.Sources", IncrementalStepRunReason.Cached));
        await AssertFreshParity(test, unrelated);
    }

    private static CompilationTest StartWithCallee(string callee, string caller = Caller)
    {
        var test = new CompilationTest(caller);
        test.Add(callee, "Leaf.cs");
        test.Run().AssertValid();
        return test;
    }

    private static void AssertPlanReread(RunResult run)
    {
        var step = Assert.Single(run.Result.TrackedSteps["Foam.Root.PlanNodeSemantics"]
            .SelectMany(step => step.Outputs),
            output => output.Value is ValueTuple<RecordGenerationInfo, PlanNodeSemanticsInfo> entry
                && entry.Item1.Contract.Identity.DisplayName == "Api.Read"
                && output.Reason != IncrementalStepRunReason.Removed);
        Assert.NotEqual(IncrementalStepRunReason.Cached, step.Reason);
    }

    private static Task AssertFreshParity(CompilationTest test, RunResult edited)
        => AssertFreshParity(test.RunFresh(), edited);

    private static async Task AssertFreshParity(RunResult fresh, RunResult edited)
    {
        Assert.Equal(Sources(fresh), Sources(edited));
        Assert.Equal(await Diagnostics(fresh), await Diagnostics(edited));

        static IEnumerable<(string Hint, string Text)> Sources(RunResult run) => run.Result.GeneratedSources
            .Select(source => (source.HintName, source.SourceText.ToString())).OrderBy(source => source.HintName);

        static async Task<string[]> Diagnostics(RunResult run) => (await run.AnalyzeAsync())
            .Concat(run.Output.GetDiagnostics(TestContext.Current.CancellationToken))
            .Select(diagnostic => JsonSerializer.Serialize(new
            {
                diagnostic.Id,
                Message = diagnostic.GetMessage(CultureInfo.InvariantCulture),
                diagnostic.Severity,
                diagnostic.IsSuppressed,
                Location = Site(diagnostic.Location),
                AdditionalLocations = diagnostic.AdditionalLocations.Select(Site),
                Properties = diagnostic.Properties.OrderBy(property => property.Key, StringComparer.Ordinal)
            })).Order(StringComparer.Ordinal).ToArray();

        static object Site(Location location) => new
        {
            location.Kind,
            location.SourceSpan,
            LineSpan = location.GetLineSpan().ToString(),
            MappedLineSpan = location.GetMappedLineSpan().ToString()
        };
    }
}
