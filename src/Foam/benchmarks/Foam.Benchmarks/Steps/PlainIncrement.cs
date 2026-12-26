namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct PlainIncrement(int Value)
{
    /// <summary>Increments the input.</summary>
    private int Execute() => Increment(Value);

    internal static int Increment(int value) => value + 1;
}
