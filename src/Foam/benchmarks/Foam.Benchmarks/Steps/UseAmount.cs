using static Foam.Flow;

namespace Foam.Benchmarks;

[Step]
internal sealed partial record UseAmount(Action<int> Release)
{
    private IStep<int> Execute()
        => Using(
            Calculations.AddAmount(1, 1),
            amount => Calculations.MultiplyAmount(amount, 2),
            amount => Calculations.ReleaseAmount(amount, Release));
}
