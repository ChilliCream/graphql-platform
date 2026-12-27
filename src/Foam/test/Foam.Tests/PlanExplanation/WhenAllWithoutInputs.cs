using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record WhenAllWithoutInputs
{
    private IStep<int> Execute() => WhenAll(Compute(1), Compute(2)).Then((x, y) => Hold(x));
}
