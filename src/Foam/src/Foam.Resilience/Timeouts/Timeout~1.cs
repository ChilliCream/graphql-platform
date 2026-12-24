using System.ComponentModel;
using System.Diagnostics;

namespace Foam.Resilience;

/// <summary>
/// Requests cancellation at the deadline and waits for the actual outcome.
/// </summary>
[StepContract([typeof(TimedOut)], [], [], [], preservesChild: true)]
public readonly record struct Timeout<T>(IStep<T> Next, TimeSpan Duration) : IStep<T>
{
    /// <summary>
    /// The time allowed for each execution.
    /// </summary>
    public TimeSpan Duration { get; } = Validate(Duration);

    /// <summary>
    /// The immutable deadline execution plan.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Plan<Timeout<T>, T> Plan { get; } =
        new(
            PlanNode.CallForwardingChild<Timeout<T>, TimeoutBody<T>, T>(
                static (ref Timeout<T> step, Scope _) => new(step.Next, step.Duration),
                static () => TimeoutBody<T>.__FoamSharedPlan,
                childInput: 0,
                declaredErrors: [typeof(TimedOut)]));

    /// <summary>
    /// The shared root used by compositions that call this wrapper.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PlanNode<Timeout<T>, T> __FoamSharedPlan => Plan.Root;

    IPlan<T> IStep<T>.Plan => Plan;

    // The default IStep<T>.RunAsync does the same, but it boxes this struct and so allocates on every run.
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    ValueTask<Result<T>> IStep<T>.RunAsync(StepContext context) => context.Runtime.RunAsync(Plan, this, context);

    private static TimeSpan Validate(TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);

        return duration;
    }
}
