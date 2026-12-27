using System.Runtime.CompilerServices;

namespace HotChocolate;

internal sealed class DefaultQueryableExecutable<T>(IQueryable<T> source, Func<IQueryable<T>, string>? printer = null)
    : Executable<T>
    , IQueryableExecutable<T>
{
    private readonly Func<IQueryable<T>, string> _printer = printer ?? (q => q.ToString() ?? string.Empty);

    public override object Source => source;

    public bool IsInMemory { get; } = source is EnumerableQuery;

    IQueryable<T> IQueryableExecutable<T>.Source => source;

    public IQueryableExecutable<T> WithSource(IQueryable<T> src)
        => new DefaultQueryableExecutable<T>(src);

    public IQueryableExecutable<TQuery> WithSource<TQuery>(IQueryable<TQuery> src)
        => new DefaultQueryableExecutable<TQuery>(src);

    public override ValueTask<T?> FirstOrDefaultAsync(CancellationToken cancellationToken = default)
    {
        if (source is EnumerableQuery)
        {
            return new ValueTask<T?>(source.FirstOrDefault());
        }

        return FirstOrDefaultFromDataSourceAsync(cancellationToken);
    }

    private async ValueTask<T?> FirstOrDefaultFromDataSourceAsync(CancellationToken cancellationToken = default)
    {
        if (source is IAsyncEnumerable<T> asyncEnumerable)
        {
            var enumerator = asyncEnumerable.GetAsyncEnumerator(cancellationToken);
            await using var enumeratorDisposal = enumerator.ConfigureAwait(false);
            return await enumerator.MoveNextAsync().ConfigureAwait(false) ? enumerator.Current : default;
        }

        return await RunQueryAsync(source.FirstOrDefault, cancellationToken).ConfigureAwait(false);
    }

    public override ValueTask<T?> SingleOrDefaultAsync(CancellationToken cancellationToken = default)
    {
        if (source is EnumerableQuery)
        {
            return new ValueTask<T?>(SingleOrDefaultSync(source));
        }

        return SingleOrDefaultFromDataSourceAsync(cancellationToken);
    }

    private async ValueTask<T?> SingleOrDefaultFromDataSourceAsync(CancellationToken cancellationToken = default)
    {
        if (source is IAsyncEnumerable<T> asyncEnumerable)
        {
            var enumerator = asyncEnumerable.GetAsyncEnumerator(cancellationToken);
            await using var enumeratorDisposal = enumerator.ConfigureAwait(false);
            if (await enumerator.MoveNextAsync().ConfigureAwait(false))
            {
                var result = enumerator.Current;

                if (await enumerator.MoveNextAsync().ConfigureAwait(false))
                {
                    throw new InvalidOperationException("Sequence contains more than one element.");
                }

                return result;
            }

            return default;
        }

        return await RunQueryAsync(() => SingleOrDefaultSync(source), cancellationToken)
            .ConfigureAwait(false);
    }

    private static T? SingleOrDefaultSync(IQueryable<T> query)
    {
        var enumerator = query.GetEnumerator();

        try
        {
            if (enumerator.MoveNext())
            {
                var obj = enumerator.Current;

                if (enumerator.MoveNext())
                {
                    throw new InvalidOperationException("Sequence contains more than one element.");
                }

                return obj;
            }

            return default;
        }
        finally
        {
            if (enumerator is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    public override ValueTask<List<T>> ToListAsync(CancellationToken cancellationToken = default)
    {
        if (source is EnumerableQuery)
        {
            return new ValueTask<List<T>>(source.ToList());
        }

        return ToListFromDataSourceAsync(cancellationToken);
    }

    private async ValueTask<List<T>> ToListFromDataSourceAsync(CancellationToken cancellationToken = default)
    {
        if (source is IAsyncEnumerable<T> asyncEnumerable)
        {
            var result = new List<T>();

            await foreach (var element in asyncEnumerable.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                result.Add(element);
            }

            return result;
        }

        return await RunQueryAsync(source.ToList, cancellationToken).ConfigureAwait(false);
    }

    public override async IAsyncEnumerable<T> ToAsyncEnumerable(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (source is IAsyncEnumerable<T> asyncEnumerable)
        {
            await foreach (var element in asyncEnumerable.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                yield return element;
            }
        }
        else if (source is EnumerableQuery)
        {
            foreach (var element in source)
            {
                yield return element;
            }
        }
        else
        {
            var list = await RunQueryAsync(source.ToList, cancellationToken).ConfigureAwait(false);

            foreach (var element in list)
            {
                yield return element;
            }
        }
    }

    public override ValueTask<int> CountAsync(CancellationToken cancellationToken = default)
    {
        if (source is EnumerableQuery)
        {
            return new ValueTask<int>(source.Count());
        }

        return CountFromDataSourceAsync(cancellationToken);
    }

    private async ValueTask<int> CountFromDataSourceAsync(CancellationToken cancellationToken = default)
    {
        return await RunQueryAsync(source.Count, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs a synchronous query on the thread pool. The returned task never completes before
    /// the query has ended, even when <paramref name="cancellationToken"/> is canceled.
    /// </summary>
    private static async Task<TResult> RunQueryAsync<TResult>(
        Func<TResult> query,
        CancellationToken cancellationToken)
    {
        var result = await Task.Run(query, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    public override string Print() => _printer(source);
}
