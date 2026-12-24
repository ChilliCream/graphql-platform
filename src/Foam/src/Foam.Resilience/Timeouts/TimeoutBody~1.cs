using static Foam.Flow;

namespace Foam.Resilience;

[Step]
internal sealed partial record TimeoutBody<TResult>(IStep<TResult> Next, TimeSpan Duration) : IUnobservedStep
{
    private IStep<TResult> Execute()
        // Only the owner starts the timer and maps its acknowledged cancellation.
        => Using<Deadline.Lease, TResult>(
            Steps.SelectDeadline(Duration),
            lease =>
                lease.OwnsDeadline
                    ? Provide(
                        Steps
                            .StartDeadline(lease.ActiveDeadline)
                            .Then(deadline =>
                                Provide(
                                    Provide(
                                        Next,
                                        deadline.PrepareBodyToken(),
                                        () => Error<TimedOut>(deadline.AcknowledgeCancellation())),
                                    deadline)
                            ),
                        CancellationToken.None)
                    : Provide(Next, lease.ActiveDeadline.PrepareBodyToken()));
}
