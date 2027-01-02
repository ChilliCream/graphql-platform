namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record WrapTwice(int Id)
{
    private IStep<int> Execute() => ValueSteps.Pass(ValueSteps.Pass(ValueSteps.Hold(Id)));
}
