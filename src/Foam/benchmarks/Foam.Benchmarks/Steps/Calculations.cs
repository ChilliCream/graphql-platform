using static Foam.Flow;

namespace Foam.Benchmarks;

internal static partial class Calculations
{
    [Step]
    internal readonly partial record struct AddAmount(int Value, int Amount)
    {
        private Result<int> Execute() => Ok(Value + Amount);
    }

    [Step]
    internal readonly partial record struct MultiplyAmount(int Value, int Factor)
    {
        private Result<int> Execute() => Ok(Value * Factor);
    }

    [Step]
    internal readonly partial record struct PlainIncrement(int Value)
    {
        /// <summary>Increments the input.</summary>
        private int Execute() => Increment(Value);

        internal static int Increment(int value) => value + 1;
    }

    [Step]
    internal readonly partial record struct PlainIncrementAsync(int Value)
    {
        /// <summary>Increments the input without suspending.</summary>
        private ValueTask<int> Execute() => Increment(Value);

        internal static ValueTask<int> Increment(int value) => new(value + 1);
    }

    [Step]
    internal readonly partial record struct ReleaseAmount(int Amount, Action<int> Release)
    {
        private Result<Unit> Execute()
        {
            Release(Amount);
            return Ok();
        }
    }

    [Step]
    internal readonly partial record struct RequireAmount(MissingAmount Missing)
    {
        private Result<int> Execute() => Error(Missing);
    }

    [Step]
    internal readonly partial record struct ScaleAmountAfterSignal(
        int Value,
        int Factor,
        BenchmarkCompletionSignal Signal)
    {
        private async ValueTask<Result<int>> Execute()
        {
            await Signal.WaitAsync().ConfigureAwait(false);
            return Ok(Value * Factor);
        }
    }

    [Step]
    internal readonly partial record struct UnexpectedContinuation
    {
        private Result<int> Execute()
            => throw new InvalidOperationException("A failed chain must skip its continuation.");
    }
}
