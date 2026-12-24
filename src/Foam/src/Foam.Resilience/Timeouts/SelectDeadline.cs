using static Foam.Flow;

namespace Foam.Resilience;

[Step]
internal readonly partial record struct SelectDeadline(TimeSpan Duration) : IUnobservedStep
{
    private Result<Deadline.Lease> Execute(
        [Scoped] Deadline? enclosing,
        [Scoped] TimeProvider? timeProvider,
        CancellationToken cancellationToken)
    {
        // Keep the timer's duration limit even when an enclosing deadline is reused.
        if (Duration.TotalMilliseconds >= uint.MaxValue)
        {
            throw ThrowHelper.UnsupportedTimeoutDuration(Duration);
        }

        // A substituted or deferred token starts a separate cancellation scope.
        if (enclosing?.Token != cancellationToken)
        {
            enclosing = null;
        }

        var clock = enclosing?.Clock ?? timeProvider ?? TimeProvider.System;
        var startedAt = clock.GetTimestamp();
        if (enclosing is not null && enclosing.IsDueBy(startedAt, Duration))
        {
            return Ok(new Deadline.Lease(enclosing, OwnsDeadline: false));
        }

        var deadline = new Deadline(clock, startedAt, Duration, enclosing, cancellationToken);
        return Ok(new Deadline.Lease(deadline, OwnsDeadline: true));
    }
}
