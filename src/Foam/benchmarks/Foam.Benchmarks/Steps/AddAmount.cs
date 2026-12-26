using static Foam.Flow;

namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct AddAmount(int Value, int Amount)
{
    private Result<int> Execute() => Ok(Value + Amount);
}
