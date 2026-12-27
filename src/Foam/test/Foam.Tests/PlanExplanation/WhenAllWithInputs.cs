using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record WhenAllWithInputs(int Id)
{
    private IStep<int> Execute()
        => Compute(Id).Then(a => Compute(3).Then(b => WhenAll(Compute(a), Compute(b)).Then((x, y) => Hold(a + x))));
}
