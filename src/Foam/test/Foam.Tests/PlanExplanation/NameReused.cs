using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record NameReused(int Id)
{
    private IStep<int> Execute() => Compute(Id).Then(c => Compute(c + 1)).Then(c => Hold(c));
}
