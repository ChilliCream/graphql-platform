using static Foam.Benchmarks.Steps;

namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct IntermediateTotal(int Amount)
{
    private IStep<int> Execute() => BaseTotal(Amount).Then(value => AddAmount(value, 2));
}
