using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RunDiscard(int Id)
{
    private IStep<int> Execute() => Hold(Id).Then(_ => Compute(Id));
}
