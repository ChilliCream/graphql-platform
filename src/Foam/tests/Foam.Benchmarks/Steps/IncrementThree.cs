namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct IncrementThree(int Value)
{
    private IStep<int> Execute()
        => new PlainIncrement(Value)
            .Then(value => new PlainIncrement(value))
            .Then(value => new PlainIncrement(value));
}
