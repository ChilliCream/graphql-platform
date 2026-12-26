using static Foam.Flow;

namespace Foam.AotTests;

[Step]
internal readonly partial record struct RequireValue(int Value)
{
    private Result<int> Execute() => Value > 0 ? Ok(Value) : Error(new Negative(Value));
}
