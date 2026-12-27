using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ValidateWithInputs(int Id)
{
    private IStep<int> Execute()
        => Compute(Id).Then(a => Compute(3).Then(b => Validate(Hold(a), Hold(b)).Then((x, y) => Hold(a + x))));
}
