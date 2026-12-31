namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct IncrementTen(int Value)
{
    private IStep<int> Execute()
        => new Calculations.PlainIncrement(Value)
            .Then(value => new Calculations.PlainIncrement(value))
            .Then(value => new Calculations.PlainIncrement(value))
            .Then(value => new Calculations.PlainIncrement(value))
            .Then(value => new Calculations.PlainIncrement(value))
            .Then(value => new Calculations.PlainIncrement(value))
            .Then(value => new Calculations.PlainIncrement(value))
            .Then(value => new Calculations.PlainIncrement(value))
            .Then(value => new Calculations.PlainIncrement(value))
            .Then(value => new Calculations.PlainIncrement(value));
}
