using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record FinallyLast(int Id)
{
    private IStep<int> Execute() => Hold(Id).Then(a => Hold(a - 5).Finally(Note()));
}
