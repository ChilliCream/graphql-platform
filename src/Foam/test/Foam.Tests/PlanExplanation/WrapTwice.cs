using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record WrapTwice(int Id)
{
    private IStep<int> Execute() => Pass(Pass(Hold(Id)));
}
