namespace Foam;

public static partial class StepExtensions
{
    /// <summary>Runs a continuation with the 2 values of a successful tuple.</summary>
    public static IStep<TResult> Then<TFirst, TSecond, TResult>(
        this IStep<(TFirst, TSecond)> source,
        Func<TFirst, TSecond, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Then(tuple => next(tuple.Item1, tuple.Item2));
    }

    /// <summary>Runs work with the 2 values of a successful tuple and keeps the tuple on success.</summary>
    public static IStep<(TFirst, TSecond)> Do<TFirst, TSecond, TResult>(
        this IStep<(TFirst, TSecond)> source,
        Func<TFirst, TSecond, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Do(tuple => next(tuple.Item1, tuple.Item2));
    }

    /// <summary>Transforms the 2 values of a successful tuple.</summary>
    public static IStep<TResult> Map<TFirst, TSecond, TResult>(
        this IStep<(TFirst, TSecond)> source,
        Func<TFirst, TSecond, TResult> map)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(map);

        return source.Map(tuple => map(tuple.Item1, tuple.Item2));
    }

    /// <summary>Runs a continuation with the 3 values of a successful tuple.</summary>
    public static IStep<TResult> Then<TFirst, TSecond, TThird, TResult>(
        this IStep<(TFirst, TSecond, TThird)> source,
        Func<TFirst, TSecond, TThird, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Then(tuple => next(tuple.Item1, tuple.Item2, tuple.Item3));
    }

    /// <summary>Runs work with the 3 values of a successful tuple and keeps the tuple on success.</summary>
    public static IStep<(TFirst, TSecond, TThird)> Do<TFirst, TSecond, TThird, TResult>(
        this IStep<(TFirst, TSecond, TThird)> source,
        Func<TFirst, TSecond, TThird, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Do(tuple => next(tuple.Item1, tuple.Item2, tuple.Item3));
    }

    /// <summary>Transforms the 3 values of a successful tuple.</summary>
    public static IStep<TResult> Map<TFirst, TSecond, TThird, TResult>(
        this IStep<(TFirst, TSecond, TThird)> source,
        Func<TFirst, TSecond, TThird, TResult> map)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(map);

        return source.Map(tuple => map(tuple.Item1, tuple.Item2, tuple.Item3));
    }

    /// <summary>Runs a continuation with the 4 values of a successful tuple.</summary>
    public static IStep<TResult> Then<TFirst, TSecond, TThird, TFourth, TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth)> source,
        Func<TFirst, TSecond, TThird, TFourth, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Then(tuple => next(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4));
    }

    /// <summary>Runs work with the 4 values of a successful tuple and keeps the tuple on success.</summary>
    public static IStep<(TFirst, TSecond, TThird, TFourth)> Do<TFirst, TSecond, TThird, TFourth, TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth)> source,
        Func<TFirst, TSecond, TThird, TFourth, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Do(tuple => next(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4));
    }

    /// <summary>Transforms the 4 values of a successful tuple.</summary>
    public static IStep<TResult> Map<TFirst, TSecond, TThird, TFourth, TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth)> source,
        Func<TFirst, TSecond, TThird, TFourth, TResult> map)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(map);

        return source.Map(tuple => map(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4));
    }

    /// <summary>Runs a continuation with the 5 values of a successful tuple.</summary>
    public static IStep<TResult> Then<TFirst, TSecond, TThird, TFourth, TFifth, TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth, TFifth)> source,
        Func<TFirst, TSecond, TThird, TFourth, TFifth, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Then(tuple => next(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5));
    }

    /// <summary>Runs work with the 5 values of a successful tuple and keeps the tuple on success.</summary>
    public static IStep<(TFirst, TSecond, TThird, TFourth, TFifth)> Do<
        TFirst,
        TSecond,
        TThird,
        TFourth,
        TFifth,
        TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth, TFifth)> source,
        Func<TFirst, TSecond, TThird, TFourth, TFifth, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Do(tuple => next(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5));
    }

    /// <summary>Transforms the 5 values of a successful tuple.</summary>
    public static IStep<TResult> Map<TFirst, TSecond, TThird, TFourth, TFifth, TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth, TFifth)> source,
        Func<TFirst, TSecond, TThird, TFourth, TFifth, TResult> map)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(map);

        return source.Map(tuple => map(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5));
    }

    /// <summary>Runs a continuation with the 6 values of a successful tuple.</summary>
    public static IStep<TResult> Then<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth)> source,
        Func<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Then(tuple => next(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5, tuple.Item6));
    }

    /// <summary>Runs work with the 6 values of a successful tuple and keeps the tuple on success.</summary>
    public static IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth)> Do<
        TFirst,
        TSecond,
        TThird,
        TFourth,
        TFifth,
        TSixth,
        TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth)> source,
        Func<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Do(tuple => next(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5, tuple.Item6));
    }

    /// <summary>Transforms the 6 values of a successful tuple.</summary>
    public static IStep<TResult> Map<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth)> source,
        Func<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TResult> map)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(map);

        return source.Map(tuple => map(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5, tuple.Item6));
    }

    /// <summary>Runs a continuation with the 7 values of a successful tuple.</summary>
    public static IStep<TResult> Then<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh)> source,
        Func<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Then(tuple =>
            next(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5, tuple.Item6, tuple.Item7)
        );
    }

    /// <summary>Runs work with the 7 values of a successful tuple and keeps the tuple on success.</summary>
    public static IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh)> Do<
        TFirst,
        TSecond,
        TThird,
        TFourth,
        TFifth,
        TSixth,
        TSeventh,
        TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh)> source,
        Func<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Do(tuple =>
            next(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5, tuple.Item6, tuple.Item7)
        );
    }

    /// <summary>Transforms the 7 values of a successful tuple.</summary>
    public static IStep<TResult> Map<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh)> source,
        Func<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TResult> map)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(map);

        return source.Map(tuple =>
            map(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5, tuple.Item6, tuple.Item7)
        );
    }

    /// <summary>Runs a continuation with the 8 values of a successful tuple.</summary>
    public static IStep<TResult> Then<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth, TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth)> source,
        Func<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Then(tuple =>
            next(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5, tuple.Item6, tuple.Item7, tuple.Item8)
        );
    }

    /// <summary>Runs work with the 8 values of a successful tuple and keeps the tuple on success.</summary>
    public static IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth)> Do<
        TFirst,
        TSecond,
        TThird,
        TFourth,
        TFifth,
        TSixth,
        TSeventh,
        TEighth,
        TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth)> source,
        Func<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return source.Do(tuple =>
            next(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5, tuple.Item6, tuple.Item7, tuple.Item8)
        );
    }

    /// <summary>Transforms the 8 values of a successful tuple.</summary>
    public static IStep<TResult> Map<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth, TResult>(
        this IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth)> source,
        Func<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth, TResult> map)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(map);

        return source.Map(tuple =>
            map(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5, tuple.Item6, tuple.Item7, tuple.Item8)
        );
    }
}
