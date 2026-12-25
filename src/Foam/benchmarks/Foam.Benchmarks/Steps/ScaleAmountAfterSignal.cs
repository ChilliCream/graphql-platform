using static Foam.Flow;

namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct ScaleAmountAfterSignal(int Value, int Factor, BenchmarkCompletionSignal Signal)
{
    private async ValueTask<Result<int>> Execute()
    {
        await Signal.WaitAsync().ConfigureAwait(false);
        return Ok(Value * Factor);
    }
}
