using static Foam.Benchmarks.Steps;

namespace Foam.Benchmarks;

[Step]
internal sealed partial record CalculateMixedTotal(
    int Subtotal,
    int FirstFactor,
    int Charge,
    int Factor,
    int FinalFactor,
    BenchmarkCompletionSignal FirstSignal,
    BenchmarkCompletionSignal LastSignal)
{
    private IStep<int> Execute()
        => ScaleAmountAfterSignal(Subtotal, FirstFactor, FirstSignal)
            .Then(value => AddAmount(value, Charge))
            .Then(value => MultiplyAmount(value, Factor))
            .Then(value => ScaleAmountAfterSignal(value, FinalFactor, LastSignal));
}
