namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct PlainIncrementAsync(int Value)
{
    /// <summary>Increments the input without suspending.</summary>
    private ValueTask<int> Execute() => Increment(Value);

    internal static ValueTask<int> Increment(int value) => new(value + 1);
}
