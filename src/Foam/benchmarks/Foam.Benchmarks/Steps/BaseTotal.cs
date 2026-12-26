using static Foam.Benchmarks.Steps;

namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct BaseTotal(int Amount)
{
    private IStep<int> Execute() => MultiplyAmount(Amount, 2).Then(value => AddAmount(value, 3));
}
