using Foam.Resilience;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RetryAndTimeout(int Id)
{
    private IStep<int> Execute()
        => Hold(Id).Retry<int, Busy>(new RetryOn<Busy>(Schedule.Recurs(2))).Timeout(TimeSpan.FromSeconds(1));
}
