using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class StoredFactoryRequirementTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public async Task Link_Should_RejectStoredStep_When_AnAccessibleFactoryRequiresACondition(
        bool compilationReference,
        bool named,
        bool multipleFactories)
    {
        // arrange
        var library = Library(named, multipleFactories: multipleFactories);
        var type = HandType(named);

        // act
        var composed = Compile(library, compilationReference, Composition(type));
        var copied = Compile(library, compilationReference, Composition(type, copy: true));
        var executed = Compile(library, compilationReference, Executor(type));
        var copyIssues = await copied.AnalyzeAsync();
        var executorIssues = await executed.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM401", Assert.Single(composed.GeneratorDiagnostics).Id);
        Assert.Equal("FOAM205", Assert.Single(copyIssues).Id);
        var issue = Assert.Single(executorIssues);
        Assert.Equal(("FOAM410", "Lib.May"), (issue.Id, issue.Properties["foam.fact"]));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Link_Should_RejectStoredStep_When_AFactoryConditionCannotBeResolved(
        bool compilationReference,
        bool genericFactory)
    {
        // arrange
        var name = genericFactory ? "TProof" : "Unknown";
        var factory = genericFactory ? "Create<TProof>" : "Create";
        var library = Library(
            factory: $"""
            [StepFactory] public static Hand {factory}([Requires("{name}")] int value) => new(value);
            """);

        // act
        var composed = Compile(library, compilationReference, Composition("Lib.Hand"));
        var executed = Compile(library, compilationReference, Executor("Lib.Hand"));
        var issues = await executed.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM205", Assert.Single(composed.GeneratorDiagnostics).Id);
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM410", name), (issue.Id, issue.Properties["foam.fact"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_AcceptStoredStep_When_TheFactoryIsInaccessible(bool compilationReference)
    {
        // arrange
        var library = Library(accessibility: "internal");
        var source =
            Composition("Lib.Hand")
            + "\n"
            + """
                public static class Probe
                {
                    public static async System.Threading.Tasks.Task<int> ExecuteAsync()
                        => (await new Foam.StepExecutor().ExecuteAsync(new Run(new Lib.Hand(7)))).Value;
                }
                """;

        // act
        var run = Compile(library, compilationReference, source);
        var issues = await run.AnalyzeAsync();
        var value = await ExecuteAsync(library, run);

        // assert
        Assert.Empty(issues);
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Link_Should_RunTheFactoryStep_When_TheCompositionProvesItsRequirement(
        bool compilationReference,
        bool named)
    {
        // arrange
        var library = Library(named, chained: true);
        var factory = named ? "Hand<Lib.May>" : "Hand";
        var source = $$"""
            using Foam;
            using Lib;
            using static Foam.Flow;
            namespace App;

            [Step] public sealed partial record Run(int Value)
            {
                private static bool Check([Proves<Lib.May>] int value) => value > 0;

                private IStep<int> Execute() => Check(Value) ? Ok(0).{{factory}}(Value) : Ok(0);
            }

            public static class Probe
            {
                public static async System.Threading.Tasks.Task<int> ExecuteAsync()
                    => (await new StepExecutor().ExecuteAsync(new Run(7))).Value;
            }
            """;

        // act
        var run = Compile(library, compilationReference, source);
        var issues = await run.AnalyzeAsync();
        var value = await ExecuteAsync(library, run);

        // assert
        Assert.Empty(issues);
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ExecuteAsync_Should_RunTheStoredStep_When_ItsFactoryConditionIsAssumed(
        bool compilationReference,
        bool named)
    {
        // arrange
        var library = Library(named);
        var type = HandType(named);
        var source = $$"""
            using Foam;
            using Foam.Testing;
            namespace App;

            public static class Probe
            {
                public static async System.Threading.Tasks.Task<int> ExecuteAsync()
                {
                    var step = new {{type}}(7);
                    return (await new StepExecutor().ExecuteAsync(step.Assume<Lib.May>())).Value;
                }
            }
            """;

        // act
        var run = Compile(library, compilationReference, source, withTesting: true);
        var issues = await run.AnalyzeAsync();
        var value = await ExecuteAsync(library, run);

        // assert
        Assert.Empty(issues);
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Link_Should_RejectStoredStep_When_TheRequirementAssemblyIsNotReferenced(
        bool compilationReference,
        bool factoryOnly)
    {
        // arrange
        var dependency = new CompilationTest("namespace Conditions; public sealed class May;", "Conditions").Run();
        var library = Library(
            input: factoryOnly ? "" : "[Requires<Conditions.May>] ",
            factory: factoryOnly
                ? "[StepFactory] public static Hand Create([Requires<Conditions.May>] int value) => new(value);"
                : "",
            dependency: dependency.EmitReference());

        // act
        var composed = Compile(library, compilationReference, Composition("Lib.Hand"));
        var executed = Compile(library, compilationReference, Executor("Lib.Hand"));
        var issues = await executed.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM205", Assert.Single(composed.GeneratorDiagnostics).Id);
        Assert.Equal("FOAM410", Assert.Single(issues).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_NameTheFactoryClass_When_AnExtensionFactoryHasDifferentInputs(bool compilationReference)
    {
        // arrange
        var library = Library(
            input: "[Requires<May>] ",
            chained: true,
            factory: """
            extension(IStep<int> next)
            {
                [StepFactory] public Hand Hand([Requires<May>] int number) => new(next, number);
            }
            """);
        const string source = """
            using Foam;

            [Step] public sealed partial record Run(int Value)
            {
                private IStep<int> Execute() => new Lib.Hand(Flow.Ok(0), Value);
            }
            """;

        // act
        var run = Compile(library, compilationReference, source);

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", issue.Id);
        Assert.Equal(
            "'Run' cannot compose 'new Lib.Hand(Flow.Ok(0), Value)'. "
                + "The constructor does not match factory 'Lib.HandStepExtensions.Hand', which declares requirements. "
                + "Use the 'Lib.HandStepExtensions.Hand' factory and prove the conditions it requires. "
                + "Do not cast the expression to 'IStep<T>' to hide its shape. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam201 or "
                + "docs/diagnostics/foam201.md in the Foam package.",
            issue.GetMessage());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_ListTheConditionOnce_When_TheFactoryRepeatsIt(bool compilationReference)
    {
        // arrange
        var library = Library(input: "[Requires<May>] ");

        // act
        var run = Compile(library, compilationReference, Executor("Lib.Hand"));
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM410", issue.Id);
        Assert.Equal(
            "'step' requires 'Lib.May' on input 'Value'. Foam verifies this only in the Execute of a composition. "
                + "Call 'Hand' in a [Step] that establishes 'Lib.May' first, and run that step. "
                + "Do not remove the condition from 'Hand'. See https://chillicream.com/docs/foam/diagnostics/foam410 "
                + "or docs/diagnostics/foam410.md in the Foam package.",
            issue.GetMessage());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_OmitAssumptionAdvice_When_TheRemainingConditionIsUnknown(
        bool compilationReference)
    {
        // arrange
        var library = Library(
            input: "[Requires<May>] ",
            factory: """
            [StepFactory] public static Hand Create([Requires("Unknown")] int value) => new(value);
            """);
        var source =
            "using Foam.Testing;\n"
            + Executor("Lib.Hand")
                .Replace("ExecuteAsync(step)", "ExecuteAsync(step.Assume<Lib.May>())", StringComparison.Ordinal);

        // act
        var run = Compile(library, compilationReference, source, withTesting: true);
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM410", issue.Id);
        Assert.Equal(
            "'step.Assume<Lib.May>()' does not name 'Unknown', which 'Hand' requires on input 'value'. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam410 or "
                + "docs/diagnostics/foam410.md in the Foam package.",
            issue.GetMessage());
    }

    private static string HandType(bool named) => named ? "Lib.Hand<Lib.May>" : "Lib.Hand";

    private static string Composition(string type, bool copy = false)
        => $$"""
            using Foam;
            namespace App;

            [Step] public sealed partial record Run({{type}} Stored)
            {
                private IStep<{{(copy ? type : "int")}}> Execute()
                    => {{(copy ? "Flow.Ok(0).Map(_ => Stored)" : "Stored")}};
            }
            """;

    private static string Executor(string type)
        => $$"""
            using Foam;

            public static class Probe
            {
                public static System.Threading.Tasks.ValueTask<Result<int>> Run({{type}} step)
                    => new StepExecutor().ExecuteAsync(step);
            }
            """;

    private static RunResult Compile(
        RunResult library,
        bool compilationReference,
        string source,
        bool withTesting = false)
        => new CompilationTest(
            source,
            reference: compilationReference ? library.Output.ToMetadataReference() : library.EmitReference(),
            withTesting: withTesting,
            withImplementationOutput: true).Run();

    private static RunResult Library(
        bool named = false,
        string accessibility = "public",
        bool multipleFactories = false,
        string? factory = null,
        string input = "",
        MetadataReference? dependency = null,
        bool chained = false)
    {
        var hand = named ? "Hand<TCondition>" : "Hand";
        var returned = named ? "Hand<TProof>" : "Hand";
        var name = (chained ? "Hand" : "Create") + (named ? "<TProof>" : "");
        var condition = named ? "Requires(nameof(TProof))" : "Requires<May>";
        var receiver = chained ? "this IStep<int> next, " : "";
        var forwarded = chained ? "next, " : "";
        factory ??=
            $"[StepFactory] {accessibility} static {returned} {name}"
            + $"({receiver}[{condition}] int value) => new({forwarded}value);";
        return new CompilationTest(
            $$"""
            using Foam;
            namespace Lib;

            public sealed class May;

            [StepContract]
            public sealed record {{hand}}({{(chained ? "IStep<int> Next, " : "")}}{{input}}int Value) : IStep<int>
            {
                private static readonly Plan<{{hand}}, int> s_plan = new(
                    PlanNode.LeafAsync<{{hand}}, int>(
                        static (ref step, _) => new(Flow.Ok(step.Value)), CallContract.Empty, []));

                IPlan<int> IStep<int>.Plan => s_plan;
            }

            public static class HandStepExtensions
            {
                {{(multipleFactories ? "[StepFactory] public static Hand Other(int value) => new(value);" : "")}}
                {{factory}}
            }
            """,
            "Library",
            reference: dependency,
            withImplementationOutput: true).Run();
    }

    private static async Task<int> ExecuteAsync(RunResult library, RunResult app)
    {
        app.AssertValid();
        var context = new AssemblyLoadContext(nameof(StoredFactoryRequirementTests), isCollectible: true);
        try
        {
            Load(library);
            var probe = Load(app).GetType("App.Probe", throwOnError: true)!;
            return await (Task<int>)probe.GetMethod("ExecuteAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }

        System.Reflection.Assembly Load(RunResult run)
        {
            using var image = new MemoryStream();
            var emitted = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
            image.Position = 0;
            return context.LoadFromStream(image);
        }
    }
}
