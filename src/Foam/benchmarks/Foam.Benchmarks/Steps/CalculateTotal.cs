using static Foam.Benchmarks.Steps;

namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct CalculateTotal(int Subtotal)
{
    private IStep<int> Execute()
        => AddAmount(Subtotal, 3)
            .Then(static value => AddAmount(value, 4))
            .Then(static value => MultiplyAmount(value, 2));
}
