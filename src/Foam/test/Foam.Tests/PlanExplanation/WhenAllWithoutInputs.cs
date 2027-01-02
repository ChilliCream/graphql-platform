using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record WhenAllWithoutInputs
{
    private IStep<int> Execute()
        => WhenAll(ValueSteps.Compute(1), ValueSteps.Compute(2)).Then((x, y) => ValueSteps.Hold(x));
}
