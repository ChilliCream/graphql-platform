namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RunDiscard(int Id)
{
    private IStep<int> Execute() => ValueSteps.Hold(Id).Then(_ => ValueSteps.Compute(Id));
}
