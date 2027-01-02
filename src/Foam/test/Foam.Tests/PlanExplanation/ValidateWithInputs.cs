using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ValidateWithInputs(int Id)
{
    private IStep<int> Execute()
        => ValueSteps
            .Compute(Id)
            .Then(a =>
                ValueSteps
                    .Compute(3)
                    .Then(b => Validate(ValueSteps.Hold(a), ValueSteps.Hold(b)).Then((x, y) => ValueSteps.Hold(a + x)))
            );
}
