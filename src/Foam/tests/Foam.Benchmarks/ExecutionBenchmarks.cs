using BenchmarkDotNet.Attributes;

namespace Foam.Benchmarks;

[MemoryDiagnoser]
public class ExecutionBenchmarks
{
    private readonly CalculateTotal _chain = new(10);
    private readonly CalculateMixedTotal _mixed = new(10, 1, 2, 3, 4, new(), new());
    private readonly MissingAmount _error = new(5);
    private readonly NestedTotal _nested = new(5);
    private int _releasedAmount;
    private UseAmount _using = null!;

    [GlobalSetup]
    public async Task SetupAsync()
    {
        _using = new(amount => _releasedAmount = amount);
        CheckInline(SynchronousChain(), 34, nameof(SynchronousChain));
        Check(await MixedChainAsync(), 144, nameof(MixedChainAsync));
        CheckInline(Recover(), 5, nameof(Recover));
        CheckInline(UsingCleanup(), 4, nameof(UsingCleanup));
        CheckInline(NestedStepCall(), 16, nameof(NestedStepCall));

        var failure = await FailingPath();
        if (failure.IsOk || !ReferenceEquals(failure.Error.Value, _error))
        {
            throw new InvalidOperationException("The failing chain did not preserve the expected error.");
        }

        if (_releasedAmount != 2)
        {
            throw new InvalidOperationException("The release step did not receive the acquired amount.");
        }
    }

    [Benchmark]
    public ValueTask<Result<int>> SynchronousChain() => _chain.RunAsync(default);

    [Benchmark]
    public ValueTask<Result<int>> MixedChainAsync()
    {
        _mixed.FirstSignal.Pause();
        _mixed.LastSignal.Pause();
        var pending = _mixed.RunAsync(default);
        _mixed.FirstSignal.Resume();
        _mixed.LastSignal.Resume();
        return pending;
    }

    [Benchmark]
    public ValueTask<Result<int>> Recover() => new RecoverAmount(_error).RunAsync(default);

    [Benchmark]
    public ValueTask<Result<int>> UsingCleanup() => _using.RunAsync(default);

    [Benchmark]
    public ValueTask<Result<int>> FailingPath() => new RejectAmount(_error).RunAsync(default);

    [Benchmark]
    public ValueTask<Result<int>> NestedStepCall() => _nested.RunAsync(default);

    private static void CheckInline(ValueTask<Result<int>> pending, int expected, string workload)
    {
        if (!pending.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException($"{workload} did not complete inline.");
        }

        Check(pending.Result, expected, workload);
    }

    private static void Check(Result<int> result, int expected, string workload)
    {
        if (!result.IsOk || result.Value != expected)
        {
            throw new InvalidOperationException($"{workload} did not return {expected}.");
        }
    }
}
