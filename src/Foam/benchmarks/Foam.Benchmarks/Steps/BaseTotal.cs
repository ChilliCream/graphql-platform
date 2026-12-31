namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct BaseTotal(int Amount)
{
    private IStep<int> Execute()
        => Calculations.MultiplyAmount(Amount, 2).Then(value => Calculations.AddAmount(value, 3));
}
