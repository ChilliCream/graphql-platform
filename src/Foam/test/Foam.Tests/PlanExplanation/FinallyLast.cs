namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record FinallyLast(int Id)
{
    private IStep<int> Execute() => ValueSteps.Hold(Id).Then(a => ValueSteps.Hold(a - 5).Finally(ValueSteps.Note()));
}
