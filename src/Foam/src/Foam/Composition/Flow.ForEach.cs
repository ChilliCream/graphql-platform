using System.Collections.Immutable;

namespace Foam;

public static partial class Flow
{
    /// <summary>
    /// Runs a step for each item in order and collects its results, stopping at the first failure.
    /// </summary>
    public static IStep<ImmutableArray<TResult>> ForEach<TItem, TResult>(
        IEnumerable<TItem> source,
        Func<TItem, IStep<TResult>> body)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(body);

        return new ForEachStep<TItem, TResult>(source, body);
    }

    /// <summary>
    /// Runs an action for each item in order, stopping at the first failure.
    /// </summary>
    public static IStep<Unit> ForEach<TItem>(IEnumerable<TItem> source, Func<TItem, IStep<Unit>> body)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(body);

        return new ForEachUnitStep<TItem>(source, body);
    }
}
