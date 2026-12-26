using static Foam.Benchmarks.Steps;
using static Foam.Flow;

namespace Foam.Benchmarks;

[Step]
internal sealed partial record UseAmount(Action<int> Release)
{
    private IStep<int> Execute()
        => Using(AddAmount(1, 1), amount => MultiplyAmount(amount, 2), amount => ReleaseAmount(amount, Release));
}
