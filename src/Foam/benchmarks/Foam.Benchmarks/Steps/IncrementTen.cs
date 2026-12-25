namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct IncrementTen(int Value)
{
    private IStep<int> Execute()
        => new PlainIncrement(Value)
            .Then(value => new PlainIncrement(value))
            .Then(value => new PlainIncrement(value))
            .Then(value => new PlainIncrement(value))
            .Then(value => new PlainIncrement(value))
            .Then(value => new PlainIncrement(value))
            .Then(value => new PlainIncrement(value))
            .Then(value => new PlainIncrement(value))
            .Then(value => new PlainIncrement(value))
            .Then(value => new PlainIncrement(value));
}
