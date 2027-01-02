using System.Diagnostics;
using System.Runtime.CompilerServices;
using static Foam.Flow;
using static Foam.Tests.CompiledValuesExtensions;

namespace Foam.Tests;

public sealed class GeneratedCompiledPlanTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_EnterTheCompiledMethodDirectly_When_TheCompositionIsAsynchronous(bool translateCancellation)
    {
        // arrange
        using var source = new CancellationTokenSource();
        StackTrace? trace = null;
        var step = new GeneratedAsyncChain(Task.CompletedTask, stack => trace = stack);
        var entry = new EntryRelay(step.RunAsync);
        Assert.True(GeneratedAsyncChain.Plan.Root.HasCompiledMethod);

        // act
        var result = translateCancellation
            ? await Provide(entry, source.Token, () => Error("canceled")).RunAsync(default)
            : await StepRuntime.Default.ExecuteAsync(entry, default);

        // assert
        Assert.Equal(42, result.Value);
        var frames = Assert.IsType<StackTrace>(trace).GetFrames();
        Assert.Contains(frames, frame => IsCompiledFrame(frame, typeof(GeneratedAsyncChain), "RunAsync"));
        var entryIndex = Array.FindIndex(frames, frame => frame.GetMethod()?.DeclaringType == typeof(EntryRelay));
        Assert.True(entryIndex > 0);
        Assert.DoesNotContain(frames[..entryIndex], frame => frame.GetMethod()?.DeclaringType == typeof(StepRuntime));
    }

    private sealed record EntryRelay(Func<StepContext, ValueTask<Result<int>>> Run) : IStep<int>
    {
        private static readonly Plan<EntryRelay, int> s_plan = new(
            PlanNode.LeafAsync<EntryRelay, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private ValueTask<Result<int>> Execute(StepContext context) => Run(context);
    }

    [Theory]
    [InlineData("sync-chain")]
    [InlineData("async-chain")]
    [InlineData("sync-query")]
    [InlineData("async-query")]
    public async Task Generate_Should_RunTheCompiledMethod_When_ThePlanIsUnchanged(string kind)
    {
        // arrange
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        StackTrace? trace = null;
        void Capture(StackTrace stack) => trace = stack;

        // act and assert
        await (kind switch
        {
            "sync-chain" => Check(GeneratedSyncChain.Plan, new GeneratedSyncChain(Capture)),
            "async-chain" => Check(GeneratedAsyncChain.Plan, new GeneratedAsyncChain(gate.Task, Capture)),
            "sync-query" => Check(GeneratedSyncQuery.Plan, new GeneratedSyncQuery(Capture)),
            _ => Check(GeneratedAsyncQuery.Plan, new GeneratedAsyncQuery(gate.Task, Capture))
        });

        async Task Check<TStep>(Plan<TStep, int> plan, TStep step) where TStep : IStep<int>
        {
            var asynchronous = kind.StartsWith("async", StringComparison.Ordinal);
            bool IsEntry(StackFrame frame) => IsCompiledFrame(frame, typeof(TStep), "RunAsync");

            Assert.True(plan.Root.HasCompiledMethod);
            var pending = StepRuntime.Default.ExecuteAsync(plan, step, default);
            var suspended = !pending.IsCompleted;
            gate.SetResult();
            Assert.Equal(42, (await pending).Value);
            Assert.Equal(asynchronous, suspended);
            Assert.Contains(Assert.IsType<StackTrace>(trace).GetFrames(), IsEntry);

            trace = null;
            var walked = await StepRuntime.Default.ExecuteAsync(plan.RewriteWithoutCompiledMethods(), step, default);
            Assert.Equal(42, walked.Value);
            Assert.DoesNotContain(Assert.IsType<StackTrace>(trace).GetFrames(), IsEntry);
        }
    }

    [Theory]
    [InlineData("sync")]
    [InlineData("async")]
    public async Task StackTrace_Should_ShowEveryComposition_When_ANestedStepThrows(string entry)
    {
        // arrange
        var authoredPath = AuthoredPath();
        var step = new GeneratedOuterTrace();

        // act
        var error = entry switch
        {
            "sync" => await Assert.ThrowsAsync<InvalidOperationException>(() => step.RunAsync(default).AsTask()),
            _ => await Assert.ThrowsAsync<InvalidOperationException>(
                () => new GeneratedOuterAsyncTrace().RunAsync(default).AsTask())
        };

        // assert
        var frames = new StackTrace(error, fNeedFileInfo: true).GetFrames();
        if (entry == "async")
        {
            AssertFrame(typeof(GeneratedOuterAsyncTrace), "RunAsync");
        }
        else
        {
            AssertFrame(typeof(GeneratedOuterTrace), "RunAsync", GeneratedOuterTrace.ExecuteLine);
            AssertFrame(typeof(GeneratedMiddleTrace), "RunAsync", GeneratedMiddleTrace.ExecuteLine);
            AssertFrame(typeof(GeneratedInnerTrace), "RunAsync", GeneratedInnerTrace.ExecuteLine);
        }
        Assert.DoesNotContain("__FoamBuildNodes", error.StackTrace);

        void AssertFrame(Type type, string name, int? line = null)
        {
            var frame = Assert.Single(frames, frame => IsCompiledFrame(frame, type, name));
            Assert.Equal(authoredPath, frame.GetFileName());
            if (line is { } expected)
            {
                Assert.Equal(expected, frame.GetFileLineNumber());
            }
        }
    }

    private static string AuthoredPath([CallerFilePath] string path = "") => path;

    private static bool IsCompiledFrame(StackFrame frame, Type owner, string name)
        => frame.GetMethod() is { DeclaringType: { } type } method
            && (type == owner && method.Name == name
                || type.DeclaringType == owner && type.Name.StartsWith($"<{name}>", StringComparison.Ordinal));
}

internal static partial class CompiledValues
{
    [Step]
    internal sealed partial record GeneratedCompiledValue(int Value)
    {
        private int Execute() => Value;
    }

    [Step]
    internal sealed partial record GeneratedProbedValue(int Value, Action<StackTrace> Capture)
    {
        private int Execute()
        {
            Capture(new StackTrace());
            return Value;
        }
    }
}

[Step]
internal sealed partial record GeneratedSyncChain(Action<StackTrace> Capture)
{
    private IStep<int> Execute()
        => GeneratedCompiledValue(20).Then(x => GeneratedProbedValue(x * 2, Capture)).Map(x => x + 2);
}

[Step]
internal sealed partial record GeneratedAsyncChain(Task Gate, Action<StackTrace> Capture)
{
    private IStep<int> Execute() => new FinishAfter(Gate).Then(_ => GeneratedProbedValue(40, Capture)).Map(x => x + 2);
}

[Step]
internal sealed partial record GeneratedSyncQuery(Action<StackTrace> Capture)
{
    private IStep<int> Execute()
        => from first in GeneratedCompiledValue(20)
           from second in GeneratedProbedValue(first * 2, Capture)
           select second + 2;
}

[Step]
internal sealed partial record GeneratedAsyncQuery(Task Gate, Action<StackTrace> Capture)
{
    private IStep<int> Execute()
        => from _ in new FinishAfter(Gate)
           from value in GeneratedProbedValue(40, Capture)
           select value + 2;
}

[Step]
internal sealed partial record GeneratedInnerTrace
{
    private IStep<int> Execute() => new GeneratedThrowTrace();
    internal static int ExecuteLine { get; } = Line() - 1;

    private static int Line([CallerLineNumber] int line = 0) => line;
}

[Step]
internal sealed partial record GeneratedMiddleTrace
{
    private IStep<int> Execute() => new GeneratedInnerTrace();
    internal static int ExecuteLine { get; } = Line() - 1;

    private static int Line([CallerLineNumber] int line = 0) => line;
}

[Step]
internal sealed partial record GeneratedOuterTrace
{
    private IStep<int> Execute() => new GeneratedMiddleTrace();
    internal static int ExecuteLine { get; } = Line() - 1;

    private static int Line([CallerLineNumber] int line = 0) => line;
}

[Step]
internal sealed partial record GeneratedOuterAsyncTrace
{
    private IStep<int> Execute() => new GeneratedAsyncThrowTrace().Then(_ => GeneratedCompiledValue(0));
}

[Step]
internal sealed partial record GeneratedAsyncThrowTrace
{
    private ValueTask<int> Execute() => ValueTask.FromException<int>(new InvalidOperationException("trace"));
}

[Step]
internal sealed partial record GeneratedThrowTrace
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int Execute() => throw new InvalidOperationException("trace");
}
