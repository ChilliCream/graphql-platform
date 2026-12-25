using System.Runtime.Loader;

namespace Foam.Analyzers.Tests;

public sealed class CompiledAsyncEntryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_MatchTheNodeWalk_When_AnAsyncMethodHasASynchronousRoot(bool translateCancellation)
    {
        // arrange
        // CompilationTest uses normal compiler async lowering, like a package consumer.
        var test = new CompilationTest("""
            using System;
            using System.Diagnostics;
            using System.Linq;
            using System.Threading;
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static Consumer.Steps;

            namespace Consumer;

            [Step]
            internal sealed partial record Probe(Func<int> Read)
            {
                private int Execute() => Read();
            }

            internal sealed record Missing(int Value);

            [Step]
            internal sealed partial record Reject(int Value)
            {
                private Result<int> Execute() => Error(new Missing(Value));
            }

            [Step]
            internal sealed partial record Inner(int Value)
            {
                private IStep<int> Execute() => Reject(Value).OrElse(failure => failure switch { Missing error => Ok(error.Value + 1), _ => failure });
            }

            [Step]
            internal sealed partial record Outer(Func<int> Read)
            {
                private IStep<int> Execute() => Probe(Read).Then(value => Inner(value));

                public static async Task<(bool SyncRoot, int Entry, int Walked, bool RanCompiled)> Inspect(bool translateCancellation)
                {
                    var ranCompiled = false;
                    var step = new Outer(() =>
                    {
                        ranCompiled = new StackTrace().GetFrames().Any(frame =>
                            frame.GetMethod()?.DeclaringType is { } type && type.DeclaringType == typeof(Outer)
                                && type.Name.StartsWith("<RunAsync>", StringComparison.Ordinal));
                        return 41;
                    });
                    var walked = Plan.RewriteWithoutCompiledMethods();
                    using var source = new CancellationTokenSource();
                    async Task<int> Run(Func<StepContext, ValueTask<Result<int>>> run) => (translateCancellation
                        ? await Provide(new Relay(run), source.Token, () => Error("translated")).RunAsync(default)
                        : await run(default)).Value;
                    var entry = await Run(context => StepRuntime.Default.ExecuteAsync(step, context));
                    var entryRanCompiled = ranCompiled;
                    var interpreted = await Run(context => StepRuntime.Default.RunAsync(walked, step, context));
                    return (Plan.Root.IsSynchronous, entry, interpreted, entryRanCompiled);
                }

                private sealed record Relay(Func<StepContext, ValueTask<Result<int>>> Run) : IStep<int>
                {
                    private static readonly Plan<Relay, int> s_plan = new(
                        PlanNode.LeafAsync<Relay, int>(
                            static (ref step, context) => step.Execute(context),
                            CallContract.Empty,
                            []));

                    IPlan<int> IStep<int>.Plan => s_plan;

                    private ValueTask<Result<int>> Execute(StepContext context) => Run(context);
                }
            }
            """);
        var run = test.Run();
        using var image = new MemoryStream();
        var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(CompiledAsyncEntryTests), isCollectible: true);
        try
        {
            // act
            var type = context.LoadFromStream(image).GetType("Consumer.Outer", throwOnError: true)!;
            var pending = (Task<(bool SyncRoot, int Entry, int Walked, bool RanCompiled)>)type.GetMethod("Inspect")!
                .Invoke(null, [translateCancellation])!;
            var result = await pending;

            // assert
            Assert.True(result.SyncRoot);
            Assert.Equal(42, result.Entry);
            Assert.Equal(result.Walked, result.Entry);
            Assert.True(result.RanCompiled);
        }
        finally
        {
            context.Unload();
        }
    }
}
