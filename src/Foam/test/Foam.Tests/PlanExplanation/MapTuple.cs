namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record MapTuple(int Id)
{
    private IStep<int> Execute()
        => ValueSteps
            .Compute(Id)
            .Map(v => (v, v + 1))
            .Then((a, b) => ValueSteps.Hold(a - 9))
            .Then(c => ValueSteps.Hold(c));
}
