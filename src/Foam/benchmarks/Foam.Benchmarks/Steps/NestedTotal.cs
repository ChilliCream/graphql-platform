namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct NestedTotal(int Amount)
{
    private IStep<int> Execute() => new IntermediateTotal(Amount).Then(value => Calculations.AddAmount(value, 1));
}
