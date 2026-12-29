using System.Runtime.CompilerServices;

namespace Foam;

/// <summary>
/// Sequential composition, projection and error handling.
/// </summary>
public static partial class StepExtensions
{
    /// <summary>
    /// Runs a continuation with the successful value.
    /// </summary>
    public static IStep<TResult> Then<TSource, TResult>(this IStep<TSource> source, Func<TSource, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return new ThenStep<TSource, IStep<TResult>, TResult>(source, next);
    }

    /// <summary>
    /// Runs a second step on success when it needs no value from the first.
    /// </summary>
    public static IStep<TResult> Then<TSource, TResult>(this IStep<TSource> source, IStep<TResult> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return new ThenStep<TSource, IStep<TResult>, TResult>(source, _ => next);
    }

    /// <summary>
    /// Runs a check returned by a struct factory.
    /// </summary>
    public static IStep<Unit> Then<TValue, TCheck>(this IStep<TValue> source, Func<TValue, TCheck> check)
        where TCheck : struct, IStep<Unit>
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(check);

        return new ThenStep<TValue, TCheck, Unit>(source, check);
    }

    /// <summary>
    /// Runs work on success and preserves the source value if the work succeeds.
    /// </summary>
    public static IStep<TSource> Do<TSource, TResult>(this IStep<TSource> source, Func<TSource, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return new DoStep<TSource, IStep<TResult>, TResult>(source, next);
    }

    /// <summary>
    /// Runs a struct check and preserves the source value on success.
    /// </summary>
    public static IStep<TValue> Do<TValue, TCheck>(this IStep<TValue> source, Func<TValue, TCheck> check)
        where TCheck : struct, IStep<Unit>
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(check);

        return new DoStep<TValue, TCheck, Unit>(source, check);
    }

    /// <summary>
    /// Runs an independent operation after success and keeps the original value.
    /// </summary>
    public static IStep<TSource> Do<TSource, TResult>(this IStep<TSource> source, IStep<TResult> work)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(work);

        return new DoStep<TSource, IStep<TResult>, TResult>(source, _ => work);
    }

    /// <summary>
    /// Transforms the successful value.
    /// </summary>
    public static IStep<TResult> Map<TSource, TResult>(this IStep<TSource> source, Func<TSource, TResult> map)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(map);

        return new MapStep<TSource, TResult>(source, map);
    }

    /// <summary>
    /// Handles a declared failure using its error object. Return a step, a new failure,
    /// or the original error to pass it through.
    /// </summary>
    public static IStep<T> OrElse<T>(this IStep<T> source, Func<object, object> handler)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(handler);

        return new OrElseStep<T>(source, handler);
    }

    /// <summary>
    /// Runs the fallback when the source returns any declared failure.
    /// </summary>
    public static IStep<T> OrElse<T>(this IStep<T> source, IStep<T> fallback)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(fallback);

        return new OrElseStep<T>(source, _ => fallback, PassThrough: false);
    }

    /// <summary>
    /// Replaces a declared failure with the selected error object or failure, leaving success unchanged.
    /// Return the original error to pass it through.
    /// </summary>
    public static IStep<T> MapError<T>(this IStep<T> source, Func<object, object> selector)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(selector);

        return new MapErrorStep<T>(source, selector);
    }

    /// <summary>
    /// Fails when the source succeeds with null. The value that follows is not null. The function runs only then.
    /// </summary>
    public static IStep<T> IfNull<T>(this IStep<T?> source, Func<Failure> failure) where T : class
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(failure);

        return new ThenStep<T?, Result<T>, T>(source, value => value is null ? failure() : Flow.Ok(value));
    }

    /// <summary>
    /// Fails when the source succeeds with null. The value that follows is not null. The function runs only then.
    /// </summary>
    public static IStep<T> IfNull<T>(this IStep<T?> source, Func<Failure> failure) where T : struct
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(failure);

        return new ThenStep<T?, Result<T>, T>(source, value => value is { } present ? Flow.Ok(present) : failure());
    }

    /// <summary>
    /// Projects the result of a query.
    /// </summary>
    public static IStep<TResult> Select<TSource, TResult>(this IStep<TSource> source, Func<TSource, TResult> project)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(project);

        return new MapStep<TSource, TResult>(source, project);
    }

    /// <summary>
    /// Runs the step that a query selects and returns its result.
    /// </summary>
    [OverloadResolutionPriority(1)]
    public static IStep<TResult> Select<TSource, TResult>(
        this IStep<TSource> source,
        Func<TSource, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return new ThenStep<TSource, IStep<TResult>, TResult>(source, next);
    }

    /// <summary>
    /// Binds a source value to the next clause and projects both results.
    /// </summary>
    public static IStep<TResult> SelectMany<TSource, TNext, TResult>(
        this IStep<TSource> source,
        Func<TSource, IStep<TNext>> bind,
        Func<TSource, TNext, TResult> project)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(bind);
        ArgumentNullException.ThrowIfNull(project);

        return new ThenStep<TSource, IStep<TResult>, TResult>(
            source,
            value => new MapStep<TNext, TResult>(bind(value), next => project(value, next)));
    }

    /// <summary>
    /// Binds a source value to the next clause, then runs the step that the query selects and returns its result.
    /// </summary>
    [OverloadResolutionPriority(1)]
    public static IStep<TResult> SelectMany<TSource, TNext, TResult>(
        this IStep<TSource> source,
        Func<TSource, IStep<TNext>> bind,
        Func<TSource, TNext, IStep<TResult>> next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(bind);
        ArgumentNullException.ThrowIfNull(next);

        return new ThenStep<TSource, IStep<TResult>, TResult>(
            source,
            value => new ThenStep<TNext, IStep<TResult>, TResult>(bind(value), selected => next(value, selected)));
    }

    /// <summary>
    /// Runs a fallible check and keeps the value it checked.
    /// </summary>
    public static IStep<TValue> Where<TValue>(this IStep<TValue> source, Func<TValue, IStep<Unit>> check)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(check);

        return new DoStep<TValue, IStep<Unit>, Unit>(source, check);
    }
}
