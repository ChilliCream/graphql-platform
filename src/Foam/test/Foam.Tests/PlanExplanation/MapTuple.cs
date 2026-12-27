using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record MapTuple(int Id)
{
    private IStep<int> Execute() => Compute(Id).Map(v => (v, v + 1)).Then((a, b) => Hold(a - 9)).Then(c => Hold(c));
}
