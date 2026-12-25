using System.Runtime.Loader;
using System.Threading.Tasks.Sources;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class AsyncResultLeafShapeTests
{
    private const int Iterations = 4096;

    private const string Source = """
        using System;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static Consumer.Steps;

        namespace Consumer;

        [Step]
        internal sealed partial record ReadValue(Func<ValueTask<int>> Read)
        {
            private async ValueTask<Result<int>> Execute() => Ok(await Read().ConfigureAwait(false));

            public ValueTask<Result<int>> CallExecute() => Execute();
        }

        [Step]
        internal sealed partial record ReadTask(Func<ValueTask<int>> Read)
        {
            private async Task<Result<int>> Execute() => Ok(await Read().ConfigureAwait(false));

            public ValueTask<Result<int>> CallExecute() => new(Execute());
        }

        [Step]
        internal sealed partial record ReadInjected
        {
            private async ValueTask<Result<int>> Execute(Version version)
            {
                await Task.Yield();
                return Ok(version.Major);
            }
        }

        [Step]
        internal sealed partial record ReadTwice(Func<ValueTask<int>> Read)
        {
            private IStep<int> Execute() => ReadValue(Read).Then(_ => ReadValue(Read));
        }

        public static class Probe
        {
            public static (Func<ValueTask<Result<int>>> Execute, Func<ValueTask<Result<int>>> Entry) Create(
                string entry,
                Func<ValueTask<int>> read)
            {
                var step = new ReadValue(read);
                var task = new ReadTask(read);
                var context = new StepContext();
                return entry switch
                {
                    "RunAsync" => (step.CallExecute, () => step.RunAsync(context)),
                    "CallAsync" => (step.CallExecute, () => context.CallAsync<int, ReadValue>(step, typeof(Probe), 1)),
                    "ExecuteAsync" => (step.CallExecute, () => StepRuntime.Default.ExecuteAsync<int>(step, context)),
                    _ => (task.CallExecute, () => task.RunAsync(context))
                };
            }

            public static IStep<int> Injected() => new ReadInjected();

            public static ValueTask<Result<int>>[] RunEveryWay(Func<ValueTask<int>> read)
                =>
                [
                    new ReadValue(read).RunAsync(default),
                    StepRuntime.Default.ExecuteAsync<int>(new ReadValue(read), default),
                    StepRuntime.Default.ExecuteAsync(ReadValue.Plan, new ReadValue(read), default),
                    new ReadTwice(read).RunAsync(default),
                    StepRuntime.Default.ExecuteAsync(
                        ReadTwice.Plan.RewriteWithoutCompiledMethods(),
                        new ReadTwice(read),
                        default)
                ];
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_HandOutTheExecuteTask_When_ExecuteIsCompiledWithoutRuntimeAsync(bool runtimeAsync)
    {
        // arrange
        var test = new CompilationTest(Source, withRuntimeAsync: runtimeAsync);

        // act
        var run = test.Run();
        var sources = run.Result.GeneratedSources.Select(static item => item.SourceText.ToString()).ToArray();
        var generated = string.Concat(sources);

        // assert
        run.AssertValid();
        // ReadValue, ReadTask and ReadInjected are the leaves; ReadTwice is a composition and keeps its mark.
        Assert.Equal(runtimeAsync ? 0 : 3, Count(generated, "=> context.Runtime.RunAsync(Plan, this, context);"));
        Assert.Equal(runtimeAsync ? 3 : 0, Count(generated, "return await __FoamExecute(ref owner, context)"));
        Assert.Equal(runtimeAsync ? 4 : 1, Count(generated, "{ IsRunByStepEntry = true }"));

        static int Count(string text, string part) => text.Split(part).Length - 1;
    }

    [Theory]
    [InlineData("RunAsync")]
    [InlineData("CallAsync")]
    [InlineData("ExecuteAsync")]
    [InlineData("Task RunAsync")]
    public void RunAsync_Should_AllocateOnlyWhatExecuteDoes_When_TheCallSuspends(string entry)
    {
        // arrange
        using var consumer = Consumer.Load();
        var gate = new ReusableGate();
        Func<ValueTask<int>> read = gate.WaitAsync;
        var (execute, run) =
            consumer.Invoke<(Func<ValueTask<Result<int>>>, Func<ValueTask<Result<int>>>)>("Create", entry, read);

        // act
        var direct = MeasureSuspended(gate, execute);
        var bytes = MeasureSuspended(gate, run);

        // assert
        Assert.Equal(direct, bytes);
    }

    [Fact]
    public async Task RunAsync_Should_ReturnACanceledTaskBeforeBinding_When_TheContextIsAlreadyCanceled()
    {
        // arrange
        using var consumer = Consumer.Load();
        var token = new CancellationToken(canceled: true);
        var services = new AmbientServices();

        // act
        var pending = consumer
            .Invoke<IStep<int>>("Injected")
            .RunAsync(StepRuntime.Default.CreateContext(services, token))
            .AsTask();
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
        using var consumer = Consumer.Load();
        var step = consumer.Invoke<IStep<int>>("Injected");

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
        using var consumer = Consumer.Load();
        var services = new AmbientServices();
        services.Ambient.Value = 10;

        // act
        var pending = consumer
            .Invoke<IStep<int>>("Injected")
            .RunAsync(StepRuntime.Default.CreateContext(services, TestContext.Current.CancellationToken));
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
        using var consumer = Consumer.Load();
        var source = new TaskCompletionSource<int>();
        var error = new OperationCanceledException(new CancellationToken(canceled: true));
        Func<ValueTask<int>> read = () => new(source.Task);

        // act
        var runs = consumer
            .Invoke<ValueTask<Result<int>>[]>("RunEveryWay", read)
            .Select(static run => run.AsTask())
            .ToArray();
        source.SetException(error);

        // assert
        foreach (var run in runs)
        {
            Assert.Same(error, await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run));
            Assert.True(run.IsCanceled);
        }
    }

    private static long MeasureSuspended(ReusableGate gate, Func<ValueTask<Result<int>>> run)
        => Foam.Tests.Allocations.MeasureSmallestRound(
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

    // A package consumer's build: optimized and without runtime async, against Foam as it ships.
    private sealed class Consumer : IDisposable
    {
        private readonly AssemblyLoadContext _context;
        private readonly Type _probe;

        private Consumer(AssemblyLoadContext context, Type probe)
        {
            _context = context;
            _probe = probe;
        }

        public T Invoke<T>(string method, params object[] arguments)
            => (T)_probe.GetMethod(method)!.Invoke(null, arguments)!;

        public void Dispose() => _context.Unload();

        public static Consumer Load()
        {
            var test = new CompilationTest(Source);
            test.SetOptions(test.Compilation.Options.WithOptimizationLevel(OptimizationLevel.Release));
            var run = test.Run();
            run.AssertValid();
            using var image = new MemoryStream();
            var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
            image.Position = 0;
            var context = new AssemblyLoadContext(nameof(AsyncResultLeafShapeTests), isCollectible: true);
            return new(context, context.LoadFromStream(image).GetType("Consumer.Probe", throwOnError: true)!);
        }
    }

    // Completes a suspended call inline and can be reused, so it allocates nothing of its own.
    private sealed class ReusableGate : IValueTaskSource<int>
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

    private sealed class AmbientServices : IServiceProvider
    {
        public AsyncLocal<int> Ambient { get; } = new();

        public int Resolutions { get; private set; }

        public object? GetService(Type serviceType)
        {
            Resolutions++;
            Ambient.Value = 22;
            return new Version(Ambient.Value, 0);
        }
    }
}
