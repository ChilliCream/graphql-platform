namespace Foam;

public static partial class Flow
{
    /// <summary>Runs 2 steps concurrently and returns their values in written order.</summary>
    /// <remarks>
    /// A branch cancellation counts as its own exception only if the group has not requested
    /// cancellation when it observes that branch. Delivery can be later than completion.
    /// </remarks>
    public static IStep<(TFirst, TSecond)> WhenAll<TFirst, TSecond>(IStep<TFirst> first, IStep<TSecond> second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        return new WhenAllStep<TFirst, TSecond>(first, second);
    }

    /// <summary>Runs 3 steps concurrently and returns their values in written order.</summary>
    /// <remarks>
    /// A branch cancellation counts as its own exception only if the group has not requested
    /// cancellation when it observes that branch. Delivery can be later than completion.
    /// </remarks>
    public static IStep<(TFirst, TSecond, TThird)> WhenAll<TFirst, TSecond, TThird>(
        IStep<TFirst> first,
        IStep<TSecond> second,
        IStep<TThird> third)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(third);

        return new WhenAllStep<TFirst, TSecond, TThird>(first, second, third);
    }

    /// <summary>Runs 4 steps concurrently and returns their values in written order.</summary>
    /// <remarks>
    /// A branch cancellation counts as its own exception only if the group has not requested
    /// cancellation when it observes that branch. Delivery can be later than completion.
    /// </remarks>
    public static IStep<(TFirst, TSecond, TThird, TFourth)> WhenAll<TFirst, TSecond, TThird, TFourth>(
        IStep<TFirst> first,
        IStep<TSecond> second,
        IStep<TThird> third,
        IStep<TFourth> fourth)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(third);
        ArgumentNullException.ThrowIfNull(fourth);

        return new WhenAllStep<TFirst, TSecond, TThird, TFourth>(first, second, third, fourth);
    }
}
