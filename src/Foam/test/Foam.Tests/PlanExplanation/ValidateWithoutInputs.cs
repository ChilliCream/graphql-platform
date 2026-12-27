using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ValidateWithoutInputs
{
    private IStep<int> Execute() => Validate(Hold(1), Hold(2)).Then((x, y) => Hold(x));
}
