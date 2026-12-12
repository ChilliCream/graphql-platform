using System.Runtime.CompilerServices;

namespace HotChocolate;

internal sealed class DefaultAsyncEnumerableExecutable<T>(IAsyncEnumerable<T> source) : Executable<T>
{
    public override object Source => source;

    public override async ValueTask<T?> FirstOrDefaultAsync(CancellationToken cancellationToken = default)
    {
        var enumerator = source.GetAsyncEnumerator(cancellationToken);
        await using var enumeratorDisposal = enumerator.ConfigureAwait(false);
        return await enumerator.MoveNextAsync().ConfigureAwait(false)
            ? enumerator.Current
            : default;
    }

    public override async ValueTask<T?> SingleOrDefaultAsync(CancellationToken cancellationToken = default)
    {
        var enumerator = source.GetAsyncEnumerator(cancellationToken);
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

    public override async ValueTask<int> CountAsync(CancellationToken cancellationToken = default)
    {
        var count = 0;

        await foreach (var _ in source.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            checked
            {
                count++;
            }
        }

        return count;
    }

    public override async ValueTask<List<T>> ToListAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<T>();

        await foreach (var element in source.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            result.Add(element);
        }

        return result;
    }

    public override async IAsyncEnumerable<T> ToAsyncEnumerable(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var element in source.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return element;
        }
    }
}
