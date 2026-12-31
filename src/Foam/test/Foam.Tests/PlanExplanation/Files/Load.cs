namespace Foam.Tests.PlanExplanation.Files;

[Step]
internal sealed partial record Load(int Value)
{
    private IStep<int> Execute() => ValueSteps.Hold(Value);
}
