namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct CalculateTotal(int Subtotal)
{
    private IStep<int> Execute()
        => Calculations
            .AddAmount(Subtotal, 3)
            .Then(static value => Calculations.AddAmount(value, 4))
            .Then(static value => Calculations.MultiplyAmount(value, 2));
}
