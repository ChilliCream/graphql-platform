namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct IncrementTenAsync(int Value)
{
    // On the measured generator, using constructors here leaves the async calls on the node walk.
    private IStep<int> Execute()
        => Calculations
            .PlainIncrementAsync(Value)
            .Then(value => Calculations.PlainIncrementAsync(value))
            .Then(value => Calculations.PlainIncrementAsync(value))
            .Then(value => Calculations.PlainIncrementAsync(value))
            .Then(value => Calculations.PlainIncrementAsync(value))
            .Then(value => Calculations.PlainIncrementAsync(value))
            .Then(value => Calculations.PlainIncrementAsync(value))
            .Then(value => Calculations.PlainIncrementAsync(value))
            .Then(value => Calculations.PlainIncrementAsync(value))
            .Then(value => Calculations.PlainIncrementAsync(value));
}
