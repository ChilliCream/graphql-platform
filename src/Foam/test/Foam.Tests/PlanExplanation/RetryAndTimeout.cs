using Foam.Resilience;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RetryAndTimeout(int Id)
{
    private IStep<int> Execute()
        => ValueSteps.Hold(Id).Retry<int, Busy>(new RetryOn<Busy>(Schedule.Recurs(2))).Timeout(TimeSpan.FromSeconds(1));
}
