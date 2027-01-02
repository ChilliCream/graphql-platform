using System.ComponentModel;
using System.Diagnostics;

namespace Foam.Resilience;

/// <summary>
/// Repeats the child only when it reports the selected error.
/// </summary>
[StepContract([], [], [], [], preservesChild: true)]
public readonly record struct Retry<T, TError>(IStep<T> Next, RetryOn<TError> When) : IStep<T>
{
    /// <summary>
    /// The child to invoke for each attempt.
    /// </summary>
    public IStep<T> Next { get; } = Next ?? throw ThrowHelper.MissingRetryChild(nameof(Next));

    /// <summary>
    /// The failure type and schedule for additional attempts.
    /// </summary>
    public RetryOn<TError> When { get; } =
        When.Schedule is not null ? When : throw ThrowHelper.MissingRetrySchedule(nameof(When));

    /// <summary>
    /// The immutable retry operation. Callers supply the visible child through an invocation node.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Plan<Retry<T, TError>, T> Plan { get; } =
        new(
            PlanNode.LeafAsync<Retry<T, TError>, T>(
                static (ref step, context) => step.RunAttemptsAsync(context),
                contract: new() { DispatchedChildInput = 0 },
                declaredErrors: [],
                location: new("Retry~2.cs", 28, 9)));

    /// <summary>
    /// The shared root used by compositions that call this wrapper.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PlanNode<Retry<T, TError>, T> __FoamSharedPlan => Plan.Root;

    IPlan<T> IStep<T>.Plan => Plan;

    // The default IStep<T>.RunAsync does the same, but it boxes this struct and so allocates on every run.
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    ValueTask<Result<T>> IStep<T>.RunAsync(StepContext context) => context.Runtime.RunAsync(Plan, this, context);

    private async ValueTask<Result<T>> RunAttemptsAsync(StepContext context)
    {
        var clock = context.FindScoped<TimeProvider>() ?? TimeProvider.System;
        var random = context.FindScoped<Random>() ?? Random.Shared;
        var startedAt = clock.GetTimestamp();
        var attempt = 0;
        while (true)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var result = await context.InvokeAsync(Next).ConfigureAwait(false);
            if (result.IsOk || !When.Matches(result.Error))
            {
                return result;
            }

            var requested = When.GetDelay(result.Error);
            var decidedAt = clock.GetElapsedTime(startedAt);
            var grants = When.Schedule.Grants(attempt, decidedAt, random);
            if (requested is { } wait)
            {
                grants = Schedule.WithDelay(grants, wait);
            }
            if (Schedule.NextDelay(grants, TimeSpan.Zero) is not { } delay)
            {
                return result;
            }

            var waited = TimeSpan.Zero;
            do
            {
                // A single timer has a smaller range than TimeSpan. Keep long waits cancellable.
                var maximum = TimeSpan.FromMilliseconds(uint.MaxValue - 1L);
                var remaining = delay - waited;
                while (remaining > maximum)
                {
                    await Task.Delay(maximum, clock, context.CancellationToken).ConfigureAwait(false);
                    remaining -= maximum;
                }
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, clock, context.CancellationToken).ConfigureAwait(false);
                }

                // A timer can fire late, when the branch that asked for this delay is over. Another
                // branch then allows the attempt only after its own delay. A timer can also fire
                // early by the clock, which must not add another wait.
                var measured = clock.GetElapsedTime(startedAt) - decidedAt;
                waited = measured > delay ? measured : delay;
                if (Schedule.NextDelay(grants, waited) is not { } next)
                {
                    return result;
                }
                delay = next;
            } while (delay > waited);

            if (attempt < int.MaxValue)
            {
                attempt++;
            }
        }
    }
}
