namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct IntermediateTotal(int Amount)
{
    private IStep<int> Execute() => new BaseTotal(Amount).Then(value => Calculations.AddAmount(value, 2));
}
