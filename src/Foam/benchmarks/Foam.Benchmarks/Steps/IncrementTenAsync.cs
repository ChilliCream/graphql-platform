namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct IncrementTenAsync(int Value)
{
    // On the measured generator, using constructors here leaves the async calls on the node walk.
    private IStep<int> Execute()
        => Steps.PlainIncrementAsync(Value)
            .Then(value => Steps.PlainIncrementAsync(value))
            .Then(value => Steps.PlainIncrementAsync(value))
            .Then(value => Steps.PlainIncrementAsync(value))
            .Then(value => Steps.PlainIncrementAsync(value))
            .Then(value => Steps.PlainIncrementAsync(value))
            .Then(value => Steps.PlainIncrementAsync(value))
            .Then(value => Steps.PlainIncrementAsync(value))
            .Then(value => Steps.PlainIncrementAsync(value))
            .Then(value => Steps.PlainIncrementAsync(value));
}
