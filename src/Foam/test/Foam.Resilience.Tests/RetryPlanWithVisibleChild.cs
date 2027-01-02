using static Foam.Resilience.Schedule;

namespace Foam.Resilience.Tests.PlanRewriting;

[Step]
internal sealed partial record RetryPlanWithVisibleChild(int Value)
{
    private IStep<int> Execute() => new RewriteRetryRead(Value).Retry(On<RewriteRetryBusy>(Recurs(1)));
}
