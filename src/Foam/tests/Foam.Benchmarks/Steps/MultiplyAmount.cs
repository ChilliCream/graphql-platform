using static Foam.Flow;

namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct MultiplyAmount(int Value, int Factor)
{
    private Result<int> Execute() => Ok(Value * Factor);
}
