using static Foam.Benchmarks.Steps;

namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct NestedTotal(int Amount)
{
    private IStep<int> Execute() => IntermediateTotal(Amount).Then(value => AddAmount(value, 1));
}
