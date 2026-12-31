namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record NameReused(int Id)
{
    private IStep<int> Execute()
        => ValueSteps.Compute(Id).Then(c => ValueSteps.Compute(c + 1)).Then(c => ValueSteps.Hold(c));
}
