using Foam.ForwardingFixtures;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ReadYear
{
    private IStep<int> Execute() => new ReadCurrentYear();
}
