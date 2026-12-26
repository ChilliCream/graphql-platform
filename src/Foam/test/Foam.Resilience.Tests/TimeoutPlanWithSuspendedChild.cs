using static Foam.Flow;

namespace Foam.Resilience.Tests.PlanRewriting;

[Step]
internal sealed partial record TimeoutPlanWithSuspendedChild(IStep<int> Child, TimeSpan Duration, TimeProvider Clock)
{
    private IStep<int> Execute() => Provide(Child.Timeout(Duration), Clock);
}
