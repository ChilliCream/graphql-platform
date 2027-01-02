namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ShadowThen(int Id)
{
    private IStep<int> Execute()
        => ValueSteps
            .Compute(Id)
            .Then(x => ValueSteps.Compute(x + 1).Then(x => ValueSteps.Hold(x)).Then(y => ValueSteps.Compute(x + y)));
}
