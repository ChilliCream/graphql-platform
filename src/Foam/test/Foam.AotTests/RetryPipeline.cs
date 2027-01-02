using Foam.Resilience;
using static Foam.Resilience.Schedule;

namespace Foam.AotTests;

[Step]
internal sealed partial record RetryPipeline
{
    private IStep<int> Execute()
        => Values
            .RejectValue()
            .Retry(
                On<Missing>(
                    (Exponential(TimeSpan.FromMilliseconds(1)) & Recurs(1)).Jittered().UpTo(TimeSpan.FromMinutes(1)),
                    when: error => true,
                    delay: error => TimeSpan.Zero));
}
