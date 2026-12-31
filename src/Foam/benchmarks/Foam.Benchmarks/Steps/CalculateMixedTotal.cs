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
        => Calculations
            .ScaleAmountAfterSignal(Subtotal, FirstFactor, FirstSignal)
            .Then(value => Calculations.AddAmount(value, Charge))
            .Then(value => Calculations.MultiplyAmount(value, Factor))
            .Then(value => Calculations.ScaleAmountAfterSignal(value, FinalFactor, LastSignal));
}
