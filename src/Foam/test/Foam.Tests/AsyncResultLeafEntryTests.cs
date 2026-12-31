using System.Threading.Tasks.Sources;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class AsyncResultLeafEntryTests
{
    [Fact]
    public async Task RunAsync_Should_ReturnACanceledTaskBeforeBinding_When_TheContextIsAlreadyCanceled()
    {
        // arrange
        var token = new CancellationToken(canceled: true);
        var services = new AmbientServices();
        var context = StepRuntime.Default.CreateContext(services, token);

        // act
        var pending = new ReadInjectedValue().RunAsync(context).AsTask();
        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        // assert
        Assert.True(pending.IsCanceled);
        Assert.Equal(token, thrown.CancellationToken);
        Assert.Equal(0, services.Resolutions);
    }

    [Fact]
    public async Task RunAsync_Should_ReturnAFaultedTask_When_AServiceIsMissing()
    {
        // arrange
        var step = new ReadInjectedValue();

        // act
        var pending = step.RunAsync(default).AsTask();

        // assert
        Assert.True(pending.IsFaulted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
    }

    [Fact]
    public async Task RunAsync_Should_RestoreAmbientState_When_AServiceResolutionWritesIt()
    {
        // arrange
        var services = new AmbientServices();
        services.Ambient.Value = 10;

        // act
        var pending = new ReadInjectedValue().RunAsync(
            StepRuntime.Default.CreateContext(services, TestContext.Current.CancellationToken));
        var ambient = services.Ambient.Value;

        // assert
        Assert.Equal(10, ambient);
        Assert.Equal(1, services.Resolutions);
        Assert.Equal(22, (await pending).Value);
    }

    [Fact]
    public async Task RunAsync_Should_EndCanceled_When_AnAsyncExecuteIsCanceledAfterItSuspended()
    {
        // arrange
        var source = new TaskCompletionSource<int>();
        var error = new OperationCanceledException(new CancellationToken(canceled: true));
        var step = new AsyncLeaves.AwaitSource(source.Task);

        // act
        Task<Result<int>>[] runs =
        [
            step.RunAsync(default).AsTask(),
            StepRuntime.Default.ExecuteAsync<int>(step, default).AsTask(),
            StepRuntime.Default.ExecuteAsync(AsyncLeaves.AwaitSource.Plan, step, default).AsTask(),
            StepRuntime
                .Default.ExecuteAsync(AwaitSourceTwice.Plan, new AwaitSourceTwice(source.Task), default)
                .AsTask(),
            StepRuntime
                .Default.ExecuteAsync(
                    AwaitSourceTwice.Plan.RewriteWithoutCompiledMethods(),
                    new AwaitSourceTwice(source.Task),
                    default)
                .AsTask()
        ];
        source.SetException(error);

        // assert
        foreach (var run in runs)
        {
            Assert.Same(error, await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run));
            Assert.True(run.IsCanceled);
        }
    }

    private sealed class AmbientServices : IServiceProvider
    {
        public AsyncLocal<int> Ambient { get; } = new();

        public int Resolutions { get; private set; }

        public object? GetService(Type serviceType)
        {
            Resolutions++;
            Ambient.Value = 22;
            return new InjectedValue(Ambient.Value);
        }
    }

#if !DEBUG
    private const int Iterations = 4096;

    // The test projects build with runtime async, where a generated RunAsync awaits its async Execute and an async caller
    // needs no Task for it. A RunAsync that hands out Execute's task changes every one of these figures. They are those
    // of an optimized x64 build.
    [Theory]
    [InlineData("compiled", false, 368)]
    [InlineData("compiled", true, 448)]
    [InlineData("walked", false, 328)]
    [InlineData("walked", true, 552)]
    [InlineData("walked chain", false, 1104)]
    [InlineData("walked chain", true, 1400)]
    public void RunAsync_Should_AllocateThePinnedBytes_When_ACompositionSuspends(
        string shape,
        bool awaited,
        int expected)
    {
        // arrange
        var gate = new ReusableGate();
        var one = new ReadThroughGateOnce(gate);
        var chain = new ReadThroughGateThen(gate);
        var walked = ReadThroughGateOnce.Plan.RewriteWithoutCompiledMethods();
        var walkedChain = ReadThroughGateThen.Plan.RewriteWithoutCompiledMethods();
        Func<ValueTask<Result<int>>> run = (shape, awaited) switch
        {
            ("compiled", false) => () => one.RunAsync(default),
            ("compiled", true) => () => AwaitAsync(one),
            ("walked", false) => () => StepRuntime.Default.ExecuteAsync(walked, one, default),
            ("walked", true) => () => AwaitAsync(walked, one),
            ("walked chain", false) => () => StepRuntime.Default.ExecuteAsync(walkedChain, chain, default),
            ("walked chain", true) => () => AwaitAsync(walkedChain, chain),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };

        // act
        var bytes = MeasureSuspended(gate, run);

        // assert
        Assert.Equal(expected, bytes / (double)Iterations);
    }

    private static async ValueTask<Result<int>> AwaitAsync(ReadThroughGateOnce step) => await step.RunAsync(default);

    private static async ValueTask<Result<int>> AwaitAsync<TStep>(Plan<TStep, int> plan, TStep step)
        where TStep : IStep<int>
        => await StepRuntime.Default.ExecuteAsync(plan, step, default);

    private static long MeasureSuspended(ReusableGate gate, Func<ValueTask<Result<int>>> run)
        => Allocations.MeasureSmallestRound(
            () =>
            {
                var pending = run();
                var suspended = !pending.IsCompleted;
                gate.Complete(42);
                var succeeded = pending.IsCompletedSuccessfully && pending.Result.Value == 42;
                gate.Reset();
                return suspended && succeeded;
            },
            Iterations);
#endif
}

// Completes a suspended call inline and can be reused, so it allocates nothing of its own.
internal sealed class ReusableGate : IValueTaskSource<int>
{
    private ManualResetValueTaskSourceCore<int> _source;

    public ValueTask<int> WaitAsync() => new(this, _source.Version);

    public void Complete(int value) => _source.SetResult(value);

    public void Reset() => _source.Reset();

    public int GetResult(short token) => _source.GetResult(token);

    public ValueTaskSourceStatus GetStatus(short token) => _source.GetStatus(token);

    public void OnCompleted(
        Action<object?> continuation,
        object? state,
        short token,
        ValueTaskSourceOnCompletedFlags flags)
        => _source.OnCompleted(continuation, state, token, flags);
}

internal sealed record InjectedValue(int Value);

internal static partial class AsyncLeaves
{
    [Step]
    internal sealed partial record ReadThroughGate(ReusableGate Gate)
    {
        private async ValueTask<Result<int>> Execute() => Ok(await Gate.WaitAsync().ConfigureAwait(false));
    }
}

[Step]
internal sealed partial record ReadThroughGateOnce(ReusableGate Gate)
{
    private IStep<int> Execute() => AsyncLeaves.ReadThroughGate(Gate);
}

[Step]
internal sealed partial record ReadThroughGateThen(ReusableGate Gate)
{
    private IStep<int> Execute() => AsyncLeaves.ReadThroughGate(Gate).Then(static value => Ok(value));
}

[Step]
internal sealed partial record ReadInjectedValue
{
    private async ValueTask<Result<int>> Execute(InjectedValue injected)
    {
        await Task.Yield();
        return Ok(injected.Value);
    }
}

internal static partial class AsyncLeaves
{
    [Step]
    internal sealed partial record AwaitSource(Task<int> Source)
    {
        private async ValueTask<Result<int>> Execute() => Ok(await Source.ConfigureAwait(false));
    }
}

[Step]
internal sealed partial record AwaitSourceTwice(Task<int> Source)
{
    private IStep<int> Execute() => AsyncLeaves.AwaitSource(Source).Then(_ => AsyncLeaves.AwaitSource(Source));
}
