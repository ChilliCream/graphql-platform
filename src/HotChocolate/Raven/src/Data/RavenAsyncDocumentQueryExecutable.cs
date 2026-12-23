using System.Collections;
using System.Runtime.CompilerServices;
using Raven.Client.Documents.Session;

namespace HotChocolate.Data.Raven;

/// <summary>
/// Is the base class for an executable for the Raven.
/// </summary>
public sealed class RavenAsyncDocumentQueryExecutable<T>(IAsyncDocumentQuery<T> query) : IExecutable<T>
{
    /// <summary>
    /// The underlying <see cref="IAsyncDocumentQuery{T}"/>
    /// </summary>
    public IAsyncDocumentQuery<T> Query { get; } = query;

    /// <inheritdoc />
    public object Source => Query;

    /// <inheritdoc />
    public async ValueTask<List<T>> ToListAsync(CancellationToken cancellationToken)
        => await Query.ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    async ValueTask<IList> IExecutable.ToListAsync(CancellationToken cancellationToken)
        => await ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async IAsyncEnumerable<T> ToAsyncEnumerable(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var list = await Query.ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var item in list)
        {
            yield return item;
        }
    }

    /// <inheritdoc />
    async IAsyncEnumerable<object?> IExecutable.ToAsyncEnumerable(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var list = await Query.ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var item in list)
        {
            yield return item;
        }
    }

    /// <inheritdoc />
    public async ValueTask<T?> FirstOrDefaultAsync(CancellationToken cancellationToken)
        => await Query.FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    async ValueTask<object?> IExecutable.FirstOrDefaultAsync(CancellationToken cancellationToken)
        => await FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<T?> SingleOrDefaultAsync(CancellationToken cancellationToken)
        => await Query.SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public async ValueTask<int> CountAsync(CancellationToken cancellationToken = default)
        => await Query.CountAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    async ValueTask<object?> IExecutable.SingleOrDefaultAsync(CancellationToken cancellationToken)
        => await SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public string Print() => Query.ToString() ?? "<<empty>>";
}
