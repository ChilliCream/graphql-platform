namespace Foam;

public static partial class Flow
{
    /// <summary>Runs 2 steps in written order and returns their values as a tuple.</summary>
    /// <remarks>
    /// Every step runs. Their declared failures are collected, in written order, in one
    /// <see cref="ValidationFailed"/>. An exception or a cancellation ends the run at once.
    /// </remarks>
    public static IStep<(TFirst, TSecond)> Validate<TFirst, TSecond>(IStep<TFirst> first, IStep<TSecond> second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        return new ValidateStep<TFirst, TSecond>(first, second);
    }

    /// <summary>Runs 3 steps in written order and returns their values as a tuple.</summary>
    /// <remarks>
    /// Every step runs. Their declared failures are collected, in written order, in one
    /// <see cref="ValidationFailed"/>. An exception or a cancellation ends the run at once.
    /// </remarks>
    public static IStep<(TFirst, TSecond, TThird)> Validate<TFirst, TSecond, TThird>(
        IStep<TFirst> first,
        IStep<TSecond> second,
        IStep<TThird> third)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(third);

        return new ValidateStep<TFirst, TSecond, TThird>(first, second, third);
    }

    /// <summary>Runs 4 steps in written order and returns their values as a tuple.</summary>
    /// <remarks>
    /// Every step runs. Their declared failures are collected, in written order, in one
    /// <see cref="ValidationFailed"/>. An exception or a cancellation ends the run at once.
    /// </remarks>
    public static IStep<(TFirst, TSecond, TThird, TFourth)> Validate<TFirst, TSecond, TThird, TFourth>(
        IStep<TFirst> first,
        IStep<TSecond> second,
        IStep<TThird> third,
        IStep<TFourth> fourth)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(third);
        ArgumentNullException.ThrowIfNull(fourth);

        return new ValidateStep<TFirst, TSecond, TThird, TFourth>(first, second, third, fourth);
    }

    /// <summary>Runs 5 steps in written order and returns their values as a tuple.</summary>
    /// <remarks>
    /// Every step runs. Their declared failures are collected, in written order, in one
    /// <see cref="ValidationFailed"/>. An exception or a cancellation ends the run at once.
    /// </remarks>
    public static IStep<(TFirst, TSecond, TThird, TFourth, TFifth)> Validate<TFirst, TSecond, TThird, TFourth, TFifth>(
        IStep<TFirst> first,
        IStep<TSecond> second,
        IStep<TThird> third,
        IStep<TFourth> fourth,
        IStep<TFifth> fifth)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(third);
        ArgumentNullException.ThrowIfNull(fourth);
        ArgumentNullException.ThrowIfNull(fifth);

        return new ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth>(first, second, third, fourth, fifth);
    }

    /// <summary>Runs 6 steps in written order and returns their values as a tuple.</summary>
    /// <remarks>
    /// Every step runs. Their declared failures are collected, in written order, in one
    /// <see cref="ValidationFailed"/>. An exception or a cancellation ends the run at once.
    /// </remarks>
    public static IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth)> Validate<
        TFirst,
        TSecond,
        TThird,
        TFourth,
        TFifth,
        TSixth>(
        IStep<TFirst> first,
        IStep<TSecond> second,
        IStep<TThird> third,
        IStep<TFourth> fourth,
        IStep<TFifth> fifth,
        IStep<TSixth> sixth)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(third);
        ArgumentNullException.ThrowIfNull(fourth);
        ArgumentNullException.ThrowIfNull(fifth);
        ArgumentNullException.ThrowIfNull(sixth);

        return new ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth>(
            first,
            second,
            third,
            fourth,
            fifth,
            sixth);
    }

    /// <summary>Runs 7 steps in written order and returns their values as a tuple.</summary>
    /// <remarks>
    /// Every step runs. Their declared failures are collected, in written order, in one
    /// <see cref="ValidationFailed"/>. An exception or a cancellation ends the run at once.
    /// </remarks>
    public static IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh)> Validate<
        TFirst,
        TSecond,
        TThird,
        TFourth,
        TFifth,
        TSixth,
        TSeventh>(
        IStep<TFirst> first,
        IStep<TSecond> second,
        IStep<TThird> third,
        IStep<TFourth> fourth,
        IStep<TFifth> fifth,
        IStep<TSixth> sixth,
        IStep<TSeventh> seventh)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(third);
        ArgumentNullException.ThrowIfNull(fourth);
        ArgumentNullException.ThrowIfNull(fifth);
        ArgumentNullException.ThrowIfNull(sixth);
        ArgumentNullException.ThrowIfNull(seventh);

        return new ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh>(
            first,
            second,
            third,
            fourth,
            fifth,
            sixth,
            seventh);
    }

    /// <summary>Runs 8 steps in written order and returns their values as a tuple.</summary>
    /// <remarks>
    /// Every step runs. Their declared failures are collected, in written order, in one
    /// <see cref="ValidationFailed"/>. An exception or a cancellation ends the run at once.
    /// </remarks>
    public static IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth)> Validate<
        TFirst,
        TSecond,
        TThird,
        TFourth,
        TFifth,
        TSixth,
        TSeventh,
        TEighth>(
        IStep<TFirst> first,
        IStep<TSecond> second,
        IStep<TThird> third,
        IStep<TFourth> fourth,
        IStep<TFifth> fifth,
        IStep<TSixth> sixth,
        IStep<TSeventh> seventh,
        IStep<TEighth> eighth)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(third);
        ArgumentNullException.ThrowIfNull(fourth);
        ArgumentNullException.ThrowIfNull(fifth);
        ArgumentNullException.ThrowIfNull(sixth);
        ArgumentNullException.ThrowIfNull(seventh);
        ArgumentNullException.ThrowIfNull(eighth);

        return new ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth>(
            first,
            second,
            third,
            fourth,
            fifth,
            sixth,
            seventh,
            eighth);
    }
}
