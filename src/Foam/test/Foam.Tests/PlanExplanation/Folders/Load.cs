using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation.Folders;

[Step]
internal sealed partial record Load(int Value)
{
    private IStep<int> Execute() => Compute(Value);
}
