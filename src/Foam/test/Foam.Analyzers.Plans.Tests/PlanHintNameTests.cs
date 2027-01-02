using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class PlanHintNameTests
{
    private const string Header = "using System.Threading.Tasks;\nusing Foam;\n";
    private const string First = "Foam.PlanNodes.Shop.GetUser.0.g.cs";
    private const string Second = "Foam.PlanNodes.Shop.Getuser.0.1.g.cs";
    private const string Other = "Foam.PlanNodes.Other.Read.0.g.cs";

    [Fact]
    public async Task Generate_Should_RunBothSteps_When_CaseVariantsShareAFile()
    {
        // arrange
        var test = new CompilationTest(Header + Step("Shop", "GetUser", 1) + Step("Shop", "Getuser", 2));

        // act
        var run = test.Run();

        // assert
        Assert.Equal([First, Second], Plans(run).Select(static file => file.Hint));
        await AssertRunsAsync(run, ("Shop.GetUser", 1), ("Shop.Getuser", 2));
    }

    [Theory]
    [InlineData("Shop", "Getuser", Second)]
    [InlineData("shop", "GetUser", "Foam.PlanNodes.shop.GetUser.0.1.g.cs")]
    public async Task Generate_Should_KeepNamesAndText_When_TheFilesAreReordered(
        string secondNamespace,
        string secondName,
        string secondHint)
    {
        // arrange
        var firstSource = Header + Step("Shop", "GetUser", 1);
        var secondSource = Header + Step(secondNamespace, secondName, 2);
        var forward = new CompilationTest("");
        forward.Add(firstSource, "First.cs");
        forward.Add(secondSource, "Second.cs");
        var reverse = new CompilationTest("");
        reverse.Add(secondSource, "Second.cs");
        reverse.Add(firstSource, "First.cs");

        // act
        var first = forward.Run();
        var second = reverse.Run();

        // assert
        Assert.Equal([First, secondHint], Plans(first).Select(static file => file.Hint));
        Assert.Equal(Plans(first), Plans(second));
        await AssertRunsAsync(first, ("Shop.GetUser", 1), (secondNamespace + "." + secondName, 2));
        await AssertRunsAsync(second, ("Shop.GetUser", 1), (secondNamespace + "." + secondName, 2));
    }

    [Fact]
    public void Generate_Should_KeepBothFiles_When_BothPlansAreRejected()
    {
        // arrange
        var test = new CompilationTest(
            Header + Step("Shop", "GetUser", 1, rejected: true) + Step("Shop", "Getuser", 2, rejected: true));

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["FOAM211", "FOAM211"], run.GeneratorDiagnostics.Select(static issue => issue.Id));
        Assert.Equal([Rejected(First), Rejected(Second)], Plans(run).Select(static file => file.Hint));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_KeepTheSuffix_When_APlanChangesBetweenValidAndRejected(bool rejectsFirst)
    {
        // arrange
        var test = new CompilationTest(Header + Step("Shop", "GetUser", 1, rejectsFirst));
        test.Add(Header + Step("Shop", "Getuser", 2, rejected: !rejectsFirst), "Second.cs");
        var before = test.Run();

        // act
        test.Replace("Steps.cs", Header + Step("Shop", "GetUser", 1, rejected: !rejectsFirst));
        test.Replace("Second.cs", Header + Step("Shop", "Getuser", 2, rejectsFirst));
        var after = test.Run();

        // assert
        AssertMixedPlan(before, rejectsFirst);
        AssertMixedPlan(after, !rejectsFirst);
        Assert.Equal(1, after.Count("Foam.PlanHintSuffixes", IncrementalStepRunReason.Cached));
        await AssertRunsAsync(before, rejectsFirst ? ("Shop.Getuser", 2) : ("Shop.GetUser", 1));
        await AssertRunsAsync(after, rejectsFirst ? ("Shop.GetUser", 1) : ("Shop.Getuser", 2));
    }

    [Fact]
    public async Task Generate_Should_KeepExistingNames_When_TheCompositionAritiesDiffer()
    {
        // arrange
        const string source = """
            using System.Threading.Tasks;
            using Foam;
            namespace Shop;
            [Step] public sealed partial record Wrap(IStep<int> Next)
            {
                private IStep<int> Execute() => Next.Then(value => Flow.Ok(value));
            }
            [Step] public sealed partial record Wrap<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Next.Then(value => Flow.Ok(value));
            }
            public static class Probe
            {
                public static async Task<int[]> Run()
                {
                    var runtime = StepRuntime.Default;
                    var first = new Wrap(Flow.Ok(1));
                    var second = new Wrap<int>(Flow.Ok(2));
                    return [
                        (await runtime.RunAsync(Wrap.Plan, first, default)).Value,
                        (await runtime.RunAsync(Wrap.Plan.RewriteWithoutCompiledMethods(), first, default)).Value,
                        (await runtime.RunAsync(Wrap<int>.Plan, second, default)).Value,
                        (await runtime.RunAsync(Wrap<int>.Plan.RewriteWithoutCompiledMethods(), second, default)).Value
                    ];
                }
            }
            """;
        var test = new CompilationTest(source);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(
            ["Foam.PlanNodes.Shop.Wrap.0.g.cs", "Foam.PlanNodes.Shop.Wrap.1.g.cs"],
            Plans(run).Select(static file => file.Hint));
        await WithAssemblyAsync(
            run,
            async assembly =>
            {
                var result = await (Task<int[]>)assembly.GetType("Shop.Probe")!.GetMethod("Run")!.Invoke(null, null)!;
                Assert.Equal([1, 1, 2, 2], result);
            });
    }

    [Fact]
    public void Generate_Should_KeepOtherPlansCached_When_OneBodyChanges()
    {
        // arrange
        var test = new CompilationTest(Header + Step("Shop", "GetUser", 1));
        test.Add(Header + Step("Shop", "Getuser", 2), "Second.cs");
        test.Add(Header + Step("Other", "Read", 3), "Other.cs");
        var before = test.Run();

        // act
        test.Replace("Steps.cs", Header + Step("Shop", "GetUser", 4));
        var after = test.Run();

        // assert
        after.AssertValid();
        Assert.Equal(1, after.Count("Foam.PlanHintSuffixes", IncrementalStepRunReason.Cached));
        Assert.Equal(2, after.Count("Foam.PlanFile", IncrementalStepRunReason.Cached));
        Assert.Equal(1, after.Count("Foam.PlanFile", IncrementalStepRunReason.Modified));
        Assert.Equal(Plans(before).Where(file => file.Hint != First), Plans(after).Where(file => file.Hint != First));
    }

    [Fact]
    public async Task Generate_Should_RenameOnlyTheGroup_When_AThirdSpellingSortsFirst()
    {
        // arrange
        var test = new CompilationTest(Header + Step("Shop", "GetUser", 1));
        test.Add(Header + Step("Shop", "Getuser", 2), "Second.cs");
        test.Add(Header + Step("Other", "Read", 3), "Other.cs");
        var before = test.Run();

        // act
        test.Add(Header + Step("Shop", "GETUSER", 4), "Third.cs");
        var after = test.Run();

        // assert
        Assert.Equal(
            [
                Other,
                "Foam.PlanNodes.Shop.GETUSER.0.g.cs",
                "Foam.PlanNodes.Shop.GetUser.0.1.g.cs",
                "Foam.PlanNodes.Shop.Getuser.0.2.g.cs"
            ],
            Plans(after).Select(static file => file.Hint));
        Assert.Equal(Plans(before).Single(file => file.Hint == Other), Plans(after).Single(file => file.Hint == Other));
        await AssertRunsAsync(after, ("Shop.GetUser", 1), ("Shop.Getuser", 2), ("Shop.GETUSER", 4), ("Other.Read", 3));
    }

    private static void AssertMixedPlan(RunResult run, bool rejectsFirst)
    {
        Assert.Equal("FOAM211", Assert.Single(run.GeneratorDiagnostics).Id);
        Assert.Equal(
            rejectsFirst ? [Second, Rejected(First)] : [First, Rejected(Second)],
            Plans(run).Select(static file => file.Hint));
    }

    private static string Rejected(string hint) => hint.Replace("PlanNodes", "RejectedPlan", StringComparison.Ordinal);

    private static (string Hint, string Text)[] Plans(RunResult run)
        => run
            .Result.GeneratedSources.Where(static file =>
                file.HintName.StartsWith("Foam.PlanNodes.", StringComparison.Ordinal)
                || file.HintName.StartsWith("Foam.RejectedPlan.", StringComparison.Ordinal)
            )
            .OrderBy(static file => file.HintName, StringComparer.Ordinal)
            .Select(static file => (file.HintName, file.SourceText.ToString()))
            .ToArray();

    private static async Task AssertRunsAsync(RunResult run, params (string Name, int Expected)[] steps)
    {
        Assert.Empty(run.Output.GetDiagnostics().Where(static issue => issue.Severity >= DiagnosticSeverity.Warning));
        await WithAssemblyAsync(
            run,
            async assembly =>
            {
                foreach (var (name, expected) in steps)
                {
                    var probe = assembly.GetType(name)!.GetMethod("Probe")!;
                    Assert.Equal([expected, expected], await (Task<int[]>)probe.Invoke(null, null)!);
                }
            });
    }

    private static async Task WithAssemblyAsync(RunResult run, Func<System.Reflection.Assembly, Task> action)
    {
        using var stream = new MemoryStream();
        var emitted = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        stream.Position = 0;
        var load = new AssemblyLoadContext(nameof(PlanHintNameTests), isCollectible: true);
        try
        {
            await action(load.LoadFromStream(stream));
        }
        finally
        {
            load.Unload();
        }
    }

    private static string Step(string ns, string name, int value, bool rejected = false)
    {
        var body = rejected ? $"{{ var value = {value}; return Flow.Ok(value); }}" : $"=> Flow.Ok({value});";
        return $$"""

            namespace {{ns}}
            {
                [Step] public sealed partial record {{name}}
                {
                    private IStep<int> Execute() {{body}}

                    public static async Task<int[]> Probe()
                    {
                        var runtime = StepRuntime.Default;
                        var step = new {{name}}();
                        return [
                            (await runtime.RunAsync(Plan, step, default)).Value,
                            (await runtime.RunAsync(Plan.RewriteWithoutCompiledMethods(), step, default)).Value
                        ];
                    }
                }
            }
            """;
    }
}
