namespace Foam.Resilience;

/// <summary>
/// Describes delays before additional attempts. A null delay stops the retry loop.
/// </summary>
/// <remarks>
/// A schedule holds no state between attempts, so concurrent runs can share one.
/// </remarks>
public abstract partial class Schedule
{
    private Schedule() { }

    /// <summary>
    /// Gets the delay before an additional attempt by zero-based index.
    /// </summary>
    /// <param name="index">The zero-based index of the additional attempt.</param>
    /// <param name="elapsed">The time since the retry started, including the first attempt.</param>
    /// <param name="random">
    /// The source of jitter, or null to use <see cref="Random.Shared"/>.
    /// </param>
    /// <returns>
    /// The delay, zero for an immediate retry, or null when the schedule ends.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The index or the elapsed time is negative.
    /// </exception>
    public TimeSpan? Delay(int index, TimeSpan elapsed = default, Random? random = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);

        return NextDelay(Grants(index, elapsed, random ?? Random.Shared), TimeSpan.Zero);
    }

    /// <summary>
    /// Creates a schedule that caps each delay and preserves the attempt count.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The maximum is negative.
    /// </exception>
    public Schedule MaxDelay(TimeSpan maximum)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximum, TimeSpan.Zero);

        return new CappedSchedule(this, maximum);
    }

    /// <summary>
    /// Creates a schedule that shortens each delay at random to between half and all of its length.
    /// </summary>
    /// <remarks>
    /// Apply <see cref="MaxDelay"/> first to keep delays at the cap different from each other.
    /// </remarks>
    public Schedule Jittered() => new JitteredSchedule(this);

    /// <summary>
    /// Creates a schedule that starts no new attempt later than the budget after the retry started.
    /// </summary>
    /// <remarks>
    /// An attempt whose delay would end after the budget is not waited for. A running attempt is not
    /// cancelled; use a timeout for that.
    /// </remarks>
    /// <param name="budget">The time from the start of the first attempt.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The budget is zero or negative.
    /// </exception>
    public Schedule UpTo(TimeSpan budget)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(budget, TimeSpan.Zero);

        return new BudgetSchedule(this, budget);
    }

    /// <summary>
    /// Stops when either schedule ends. Uses the longer delay.
    /// </summary>
    public static Schedule operator &(Schedule left, Schedule right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        return new BothSchedule(left, right);
    }

    /// <summary>
    /// Stops when both schedules end. Uses the shorter available delay.
    /// </summary>
    public static Schedule operator |(Schedule left, Schedule right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        return new EitherSchedule(left, right);
    }

    // The same ends, for a caller that waits this long instead of what the schedule asks for.
    internal static Grant[] WithDelay(Grant[] grants, TimeSpan delay)
        => Array.ConvertAll(grants, grant => grant with { Delay = delay });

    // The waits and ends with which attempt index + 1 may start, in order of delay. Each node is
    // evaluated once per decision.
    internal abstract Grant[] Grants(int index, TimeSpan elapsed, Random random);

    // The delay to wait to after already waiting this long, or null when no branch allows the attempt
    // anymore. A branch that is over by then does not count, however short its delay.
    internal static TimeSpan? NextDelay(Grant[] grants, TimeSpan waited)
    {
        foreach (var grant in grants)
        {
            var delay = grant.Delay > waited ? grant.Delay : waited;
            if (delay <= grant.Latest)
            {
                return delay;
            }
        }

        return null;
    }

    /// <summary>
    /// Pairs this retry timing with a specific declared failure.
    /// </summary>
    /// <typeparam name="TError">
    /// The type of the failure. Only a failure declared with exactly this type is retried.
    /// </typeparam>
    /// <param name="schedule">Limits the additional attempts and sets the delay before each.</param>
    /// <param name="when">
    /// Decides from the error whether it is retried. When it returns false, the failure goes to the
    /// caller unchanged and no attempt is used. null retries every failure of the type. An exception
    /// that it throws reaches the caller.
    /// </param>
    /// <param name="delay">
    /// Returns the delay that the error asks for. It replaces the delay of the schedule, including the
    /// effect of <see cref="MaxDelay"/> and <see cref="Jittered"/>. The schedule still limits the
    /// attempts: a delay that would end after an <see cref="UpTo"/> budget is not waited for, and the
    /// failure goes to the caller at once. Zero or a negative value retries at once. When it returns
    /// null, or without it, the delay of the schedule applies. An exception that it throws reaches the
    /// caller.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The schedule is null.
    /// </exception>
    public static RetryOn<TError> On<TError>(
        Schedule schedule,
        Func<TError, bool>? when = null,
        Func<TError, TimeSpan?>? delay = null)
        where TError : notnull
    {
        ArgumentNullException.ThrowIfNull(schedule);

        return new(schedule, when, delay);
    }

    /// <summary>
    /// Allows the specified number of immediate retries after the initial attempt.
    /// </summary>
    public static Schedule Recurs(int retries)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(retries);

        return new RecursSchedule(retries);
    }

    /// <summary>
    /// Spaces retries by a fixed interval, without limiting their number.
    /// </summary>
    public static Schedule Spaced(TimeSpan interval)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(interval, TimeSpan.Zero);

        return new SpacedSchedule(interval);
    }

    /// <summary>
    /// Doubles the delay after each retry, saturating at the maximum time span.
    /// </summary>
    public static Schedule Exponential(TimeSpan initial)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(initial, TimeSpan.Zero);

        return new ExponentialSchedule(initial);
    }
}
