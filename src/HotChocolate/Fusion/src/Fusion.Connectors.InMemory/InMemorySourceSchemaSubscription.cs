using System.Runtime.CompilerServices;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Transport.Formatters;

namespace HotChocolate.Fusion.Execution.Clients;

/// <summary>
/// A subscription that <see cref="InMemorySourceSchemaClient"/> has established. It owns the
/// response stream and the request buffer until it is disposed.
/// </summary>
internal sealed class InMemorySourceSchemaSubscription : ISourceSchemaSubscription
{
    private readonly OperationPlanContext _context;
    private readonly IResponseStream _stream;
    private readonly ChunkedArrayWriter? _buffer;
    private readonly JsonResultFormatter _formatter;
    private int _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="InMemorySourceSchemaSubscription"/>.
    /// </summary>
    /// <param name="context">The context that the subscription events are read for.</param>
    /// <param name="stream">The response stream, which the subscription takes over.</param>
    /// <param name="buffer">The request buffer, which the subscription takes over.</param>
    /// <param name="formatter">The formatter that serializes the events.</param>
    public InMemorySourceSchemaSubscription(
        OperationPlanContext context,
        IResponseStream stream,
        ChunkedArrayWriter? buffer,
        JsonResultFormatter formatter)
    {
        _context = context;
        _stream = stream;
        _buffer = buffer;
        _formatter = formatter;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceSchemaResult> ReadEventsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Each event is materialized into the arena handed out by the memory source that is
        // active when the enumeration starts, which mints a fresh arena for every event so that
        // each event document is backed by its own arena.
        var arenaSource = _context.MemorySource;

        await foreach (var operationResult in _stream
            .ReadResultsAsync()
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            var arena = arenaSource.GetNextArena();
            var document = OperationResultSerializer.SerializeToDocument(
                arena,
                operationResult,
                _formatter);
            yield return new SourceSchemaResult(CompactPath.Root, document);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try
            {
                await _stream.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _buffer?.Dispose();
            }
        }
    }
}
