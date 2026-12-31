using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ValidateWithoutInputs
{
    private IStep<int> Execute() => Validate(ValueSteps.Hold(1), ValueSteps.Hold(2)).Then((x, y) => ValueSteps.Hold(x));
}
