using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ShadowThen(int Id)
{
    private IStep<int> Execute() => Compute(Id).Then(x => Compute(x + 1).Then(x => Hold(x)).Then(y => Compute(x + y)));
}
