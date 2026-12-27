using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record UseAfterHold(int Id)
{
    private IStep<int> Execute() => Hold(Id).Then(a => Using(Hold(a - 5), held => Compute(held), _ => Note()));
}
