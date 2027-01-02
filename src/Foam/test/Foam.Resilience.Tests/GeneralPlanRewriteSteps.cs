using static Foam.Flow;
using static Foam.Resilience.Schedule;

namespace Foam.Resilience.Tests.PlanRewriting;

[Step]
internal readonly partial record struct RewriteRetryRead(int Value)
{
    private Result<int> Execute() => Value < 0 ? Error(new RewriteRetryBusy()) : Ok(Value);
}

[Step]
internal readonly partial record struct RewriteRetryAlternate(int Value)
{
    private Result<int> Execute() => Ok(Value);
}

[Step]
internal sealed partial record RewriteRetryOuter<T>(IStep<T> Next)
{
    private IStep<T> Execute() => Next.Retry(On<RewriteRetryBusy>(Recurs(1)));
}

[Step]
internal sealed partial record RewriteRetryByError(IStep<int> Next, bool Transient)
{
    private IStep<int> Execute()
        => Next.Retry(On<RewriteRetryBusy>(Recurs(3), when: error => Transient, delay: error => TimeSpan.Zero));
}

[Step]
internal sealed partial record RewriteRetryRoot(int Value)
{
    private IStep<int> Execute() => new RewriteRetryOuter<int>(new RewriteRetryRead(Value));
}

internal sealed record RewriteRetryBusy;
