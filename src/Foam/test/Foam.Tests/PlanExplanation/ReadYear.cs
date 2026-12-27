using static Foam.ForwardingFixtures.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ReadYear
{
    private IStep<int> Execute() => ReadCurrentYear();
}
