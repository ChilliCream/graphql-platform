using System.ComponentModel;
using System.Reflection;
using System.Runtime.Loader;

namespace Foam.Analyzers.Tests;

public sealed class GeneratedEntryTests
{
    private const string Source = """
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static Consumer.Steps;

        namespace Consumer;

        public static class Counters
        {
            public static int Reads;
        }

        [Step]
        internal sealed partial record SyncLeaf
        {
            private int Execute() => 1;
        }

        [Step]
        internal sealed partial record AsyncLeaf
        {
            private async ValueTask<int> Execute()
            {
                await Task.Yield();
                return 2;
            }
        }

        [Step]
        internal sealed partial record SyncSeed
        {
            private int Execute()
            {
                Counters.Reads++;
                return 1;
            }
        }

        [Step]
        internal sealed partial record AsyncSeed
        {
            private async ValueTask<int> Execute()
            {
                Counters.Reads++;
                await Task.Yield();
                return 1;
            }
        }

        [Step]
        internal sealed partial record Replacement(int Value)
        {
            private int Execute() => Value;
        }

        [Step]
        internal sealed partial record SyncComposition
        {
            private IStep<int> Execute() => SyncSeed();
        }

        [Step]
        internal sealed partial record AsyncComposition
        {
            private IStep<int> Execute() => AsyncSeed();
        }

        public static class Probe
        {
            public static bool ExposesStaticPlan(string name)
                => name switch
                {
                    "SyncLeaf" => ReferenceEquals(((IStep<int>)new SyncLeaf()).Plan, SyncLeaf.Plan),
                    "AsyncLeaf" => ReferenceEquals(((IStep<int>)new AsyncLeaf()).Plan, AsyncLeaf.Plan),
                    "SyncComposition" => ReferenceEquals(((IStep<int>)new SyncComposition()).Plan, SyncComposition.Plan),
                    _ => ReferenceEquals(((IStep<int>)new AsyncComposition()).Plan, AsyncComposition.Plan)
                };

            public static async Task<(int Value, int Reads, bool Compiled)> RunSynchronous(bool rewrite)
            {
                Counters.Reads = 0;
                var plan = rewrite
                    ? SyncComposition.Plan.ReplaceAsync<SyncSeed, Replacement, int>(static _ => new Replacement(99))
                    : SyncComposition.Plan;
                var step = new SyncComposition();
                var result = await StepRuntime.Default.RunAsync(plan, step, default);
                return (result.Value, Counters.Reads, plan.Root.HasCompiledMethod);
            }

            public static async Task<(int Value, int Reads, bool Compiled)> RunAsynchronous(bool rewrite)
            {
                Counters.Reads = 0;
                var plan = rewrite
                    ? AsyncComposition.Plan.ReplaceAsync<IStep<int>, Replacement, int>(static _ => new Replacement(99))
                    : AsyncComposition.Plan;
                var step = new AsyncComposition();
                var result = await StepRuntime.Default.RunAsync(plan, step, default);
                return (result.Value, Counters.Reads, plan.Root.HasCompiledMethod);
            }
        }
        """;

    [Theory]
    [InlineData("SyncLeaf")]
    [InlineData("AsyncLeaf")]
    [InlineData("SyncComposition")]
    [InlineData("AsyncComposition")]
    public void Generate_Should_HideTheEntry_When_AStepIsGenerated(string step)
    {
        // arrange
        var test = new CompilationTest(Source);

        // act
        using var loaded = Load(test);
        var method = loaded
            .Assembly.GetType("Consumer." + step, throwOnError: true)!
            .GetMethod("RunAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(StepContext)]);

        // assert
        Assert.NotNull(method);
        Assert.Equal(EditorBrowsableState.Never, method.GetCustomAttribute<EditorBrowsableAttribute>()?.State);
    }

    [Theory]
    [InlineData("SyncLeaf")]
    [InlineData("AsyncLeaf")]
    [InlineData("SyncComposition")]
    [InlineData("AsyncComposition")]
    public void Generate_Should_ExposeTheStaticPlan_When_TheStepIsReadThroughItsInterface(string step)
    {
        // arrange
        var test = new CompilationTest(Source);

        // act
        using var loaded = Load(test);
        var exposed = (bool)
            loaded.Assembly.GetType("Consumer.Probe")!.GetMethod("ExposesStaticPlan")!.Invoke(null, [step])!;

        // assert
        Assert.True(exposed);
    }

    [Theory]
    [InlineData("SyncComposition")]
    [InlineData("AsyncComposition")]
    public void Generate_Should_AllowAReplacement_When_ACompiledMethodStartsAChild(string step)
    {
        // arrange
        var test = new CompilationTest(Source);

        // act
        var run = test.Run();
        var sources = run.Result.GeneratedSources.Select(static item => item.SourceText.ToString()).ToArray();
        var plan = Assert.Single(
            sources,
            source =>
                source.Contains($"partial record {step}\n", StringComparison.Ordinal)
                && source.Contains("Execute_Call_", StringComparison.Ordinal));

        // assert
        Assert.Contains("await context.CallAsync<", plan, StringComparison.Ordinal);
        Assert.DoesNotContain(
            sources,
            static source => source.Contains("context.Runtime.Execute", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_RunTheReplacement_When_TheCompiledPlanWasRewritten(bool asynchronous)
    {
        // arrange
        var test = new CompilationTest(Source);

        // act
        using var loaded = Load(test);
        var method = loaded
            .Assembly.GetType("Consumer.Probe")!
            .GetMethod(asynchronous ? "RunAsynchronous" : "RunSynchronous")!;
        var original = await Read(method.Invoke(null, [false])!);
        var rewritten = await Read(method.Invoke(null, [true])!);

        // assert
        Assert.Equal((1, 1, true), original);
        Assert.Equal((99, 0, false), rewritten);

        static async Task<(int, int, bool)> Read(object value) => await (Task<(int, int, bool)>)value;
    }

    [Fact]
    public async Task ExecuteAsync_Should_RunTheDerivedStep_When_AGeneratedStepDerivesFromAGeneratedStep()
    {
        // arrange
        var test = new CompilationTest(
            """
            using System.Threading.Tasks;
            using Foam;

            namespace Consumer;

            [Step]
            public partial record Base
            {
                private int Execute() => 1;
            }

            [Step]
            public sealed partial record Derived : Base
            {
                private int Execute() => 2;
            }

            public static class Probe
            {
                public static async Task<(int Direct, int Walked, int Base)> Run()
                {
                    IStep<int> derived = new Derived();
                    var direct = await default(StepContext).InvokeAsync(derived);
                    var walked = await default(StepContext).InvokeAsync(derived.Map(static value => value));
                    var parent = await default(StepContext).InvokeAsync<int>(new Base());
                    return (direct.Value, walked.Value, parent.Value);
                }
            }
            """);

        // act
        using var loaded = Load(test);
        var values = await (Task<(int, int, int)>)
            loaded.Assembly.GetType("Consumer.Probe")!.GetMethod("Run")!.Invoke(null, null)!;

        // assert
        Assert.Equal((2, 2, 1), values);
    }

    private static LoadedAssembly Load(CompilationTest test)
    {
        var run = test.Run();
        using var image = new MemoryStream();
        var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(GeneratedEntryTests), isCollectible: true);

        return new(context, context.LoadFromStream(image));
    }

    private sealed class LoadedAssembly(AssemblyLoadContext context, Assembly assembly) : IDisposable
    {
        public Assembly Assembly { get; } = assembly;

        public void Dispose() => context.Unload();
    }
}
