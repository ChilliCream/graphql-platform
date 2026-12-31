using System.Runtime.Loader;

namespace Foam.Analyzers.Tests;

public sealed class SecondaryHandwrittenRequirementTests
{
    [Theory]
    [InlineData("Factory", false, "FOAM201")]
    [InlineData("Factory", true, "FOAM201")]
    [InlineData("Stored", false, "FOAM401")]
    [InlineData("Stored", true, "FOAM401")]
    [InlineData("Executor", false, "FOAM410")]
    [InlineData("Executor", true, "FOAM410")]
    public async Task Link_Should_RejectTheStep_When_OnlyASecondaryConstructorRequiresACondition(
        string mode,
        bool sourceReference,
        string expected)
    {
        // arrange
        var guarded = Library("[Requires<May>]");
        var unguarded = Library("");
        var source = App(mode);

        // act
        var rejected = Compile(guarded, source, sourceReference);
        var issues = await rejected.AnalyzeAsync();
        var accepted = Compile(unguarded, source, sourceReference);

        // assert
        Assert.Equal(expected, Assert.Single(issues).Id);
        accepted.AssertValid();
        Assert.Empty(await accepted.AnalyzeAsync());
        Assert.Equal(7, await ExecuteAsync(unguarded, accepted));
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(false, "[Requires<May>]")]
    [InlineData(true, "")]
    [InlineData(true, "[Requires<May>]")]
    public async Task Link_Should_RejectConstruction_When_TheStepHasTwoAccessibleConstructors(
        bool sourceReference,
        string inputAttribute)
    {
        // arrange
        var library = Library(inputAttribute);
        var source = App("Constructor");

        // act
        var run = Compile(library, source, sourceReference);
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM201", Assert.Single(issues).Id);
    }

    private static string App(string mode)
    {
        var step = mode switch
        {
            "Factory" => """
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => Flow.Ok(0).Hand(Id, 1);
                }
                """,
            "Constructor" => """
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => new Lib.Hand(Flow.Ok(0), Id, 1);
                }
                """,
            "Stored" => """
                [Step] public sealed partial record Run(Lib.Hand Stored)
                {
                    private IStep<int> Execute() => Stored;
                }
                """,
            _ => ""
        };
        var root = mode switch
        {
            "Factory" or "Constructor" => "new Run(7)",
            "Stored" => "new Run(new Lib.Hand(Flow.Ok(0), 7, 1))",
            _ => "new Lib.Hand(Flow.Ok(0), 7, 1)"
        };
        return $$"""
            using Foam;
            using Lib;
            namespace App;

            {{step}}

            public static class Probe
            {
                public static async System.Threading.Tasks.Task<int> ExecuteAsync()
                    => (await new StepExecutor().ExecuteAsync({{root}})).Value;
            }
            """;
    }

    private static RunResult Compile(RunResult library, string source, bool sourceReference)
        => new CompilationTest(
            source,
            reference: sourceReference
                ? library.Output.ToMetadataReference()
                : library.EmitReference(metadataOnly: true),
            withImplementationOutput: true).Run();

    private static async Task<int> ExecuteAsync(RunResult library, RunResult app)
    {
        var context = new AssemblyLoadContext(nameof(SecondaryHandwrittenRequirementTests), isCollectible: true);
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
            var result = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result.Success, string.Join('\n', result.Diagnostics));
            image.Position = 0;
            return context.LoadFromStream(image);
        }
    }

    private static RunResult Library(string inputAttribute)
        => new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Lib;

            public sealed class May;

            [StepContract]
            public sealed record Hand(IStep<int> Next, int Value) : IStep<int>
            {
                private static readonly Plan<Hand, int> s_plan = new(
                    PlanNode.LeafAsync<Hand, int>(static (ref step, _) => new(Ok(step.Value)), CallContract.Empty, []));

                public Hand(IStep<int> next, {{inputAttribute}} int value, int tag) : this(next, value) { }

                IPlan<int> IStep<int>.Plan => s_plan;
            }

            public static class HandStepExtensions
            {
                [StepFactory] public static Hand Hand(this IStep<int> next, int value, int tag) => new(next, value, tag);
            }
            """,
            "Library",
            withImplementationOutput: true).Run();
}
