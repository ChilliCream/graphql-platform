using System.Collections.Immutable;

namespace Foam;

public static partial class Flow
{
    /// <summary>
    /// Runs a step for each item with overlapping execution and collects the results in source order.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Items start in source order on the calling thread until the loop first waits, and on a pool thread
    /// afterwards. Asynchronous work overlaps; a step that never suspends runs to its end before the next item
    /// starts. The source is read by one caller at a time and never ahead of the limit. Services that the items
    /// share, such as a <c>DbContext</c>, must be safe for concurrent use.
    /// </para>
    /// <para>
    /// The first failure, exception or cancellation cancels the running items and stops new ones. The loop waits
    /// for every started item. An exception then wins over a failure, a failure over cancellation by the caller,
    /// and within a kind the first item in source order wins. In cleanup the running items are not canceled.
    /// </para>
    /// </remarks>
    /// <param name="source">The items.</param>
    /// <param name="body">Creates the step for one item.</param>
    /// <param name="maxDegreeOfParallelism">
    /// The most items that run at once; -1 means <see cref="Environment.ProcessorCount"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="maxDegreeOfParallelism"/> is 0 or less than -1.
    /// </exception>
    public static IStep<ImmutableArray<TResult>> ParallelForEach<TItem, TResult>(
        IEnumerable<TItem> source,
        Func<TItem, IStep<TResult>> body,
        int maxDegreeOfParallelism = -1)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentOutOfRangeException.ThrowIfZero(maxDegreeOfParallelism);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDegreeOfParallelism, -1);

        return new ParallelForEachStep<TItem, TResult>(source, body, maxDegreeOfParallelism);
    }

    /// <summary>
    /// Runs an action for each item with overlapping execution.
    /// </summary>
    /// <remarks>
    /// Items start, overlap and end as in
    /// <see cref="ParallelForEach{TItem, TResult}(IEnumerable{TItem}, Func{TItem, IStep{TResult}}, int)"/>.
    /// Nothing is stored per item.
    /// </remarks>
    /// <param name="source">The items.</param>
    /// <param name="body">Creates the step for one item.</param>
    /// <param name="maxDegreeOfParallelism">
    /// The most items that run at once; -1 means <see cref="Environment.ProcessorCount"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="maxDegreeOfParallelism"/> is 0 or less than -1.
    /// </exception>
    public static IStep<Unit> ParallelForEach<TItem>(
        IEnumerable<TItem> source,
        Func<TItem, IStep<Unit>> body,
        int maxDegreeOfParallelism = -1)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentOutOfRangeException.ThrowIfZero(maxDegreeOfParallelism);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDegreeOfParallelism, -1);

        return new ParallelForEachUnitStep<TItem>(source, body, maxDegreeOfParallelism);
    }
}
