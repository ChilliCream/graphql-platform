using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record WhenAllWithInputs(int Id)
{
    private IStep<int> Execute()
        => ValueSteps
            .Compute(Id)
            .Then(a =>
                ValueSteps
                    .Compute(3)
                    .Then(b =>
                        WhenAll(ValueSteps.Compute(a), ValueSteps.Compute(b)).Then((x, y) => ValueSteps.Hold(a + x))
                    )
            );
}
