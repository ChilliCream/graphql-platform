using System.Runtime.CompilerServices;
using HotChocolate.Buffers;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Transport.Http;

namespace HotChocolate.Fusion.Execution.Clients;

/// <summary>
/// A subscription that <see cref="HttpSourceSchemaClient"/> has established. It owns the response
/// and the request buffer until it is disposed.
/// </summary>
internal sealed class HttpSourceSchemaSubscription : ISourceSchemaSubscription
{
    private readonly OperationPlanContext _context;
    private readonly ExecutionNode _node;
    private readonly HttpSourceSchemaClientConfiguration _configuration;
    private readonly GraphQLHttpResponse _response;
    private readonly ChunkedArrayWriter? _buffer;
    private int _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="HttpSourceSchemaSubscription"/>.
    /// </summary>
    /// <param name="context">The context that the subscription events are read for.</param>
    /// <param name="node">The execution node that started the subscription.</param>
    /// <param name="configuration">The configuration of the source schema client.</param>
    /// <param name="response">The streaming response, which the subscription takes over.</param>
    /// <param name="buffer">The request buffer, which the subscription takes over.</param>
    public HttpSourceSchemaSubscription(
        OperationPlanContext context,
        ExecutionNode node,
        HttpSourceSchemaClientConfiguration configuration,
        GraphQLHttpResponse response,
        ChunkedArrayWriter? buffer)
    {
        _context = context;
        _node = node;
        _configuration = configuration;
        _response = response;
        _buffer = buffer;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceSchemaResult> ReadEventsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Each event is read through the memory source that is active when the enumeration starts,
        // which hands out a fresh arena for every event so that each event document is backed by
        // its own arena.
        var arenaSource = _context.MemorySource;

        // The read timeout bounds the wait for the next bytes of the event stream, keep-alives
        // included.
        var documents = _response.ReadAsResultStreamAsync(
            arenaSource,
            requireStreaming: true,
            _configuration.SubscriptionReadTimeout);

        await foreach (var document in documents
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            var result = new SourceSchemaResult(CompactPath.Root, document);
            _configuration.OnSourceSchemaResult?.Invoke(_context, _node, result);
            yield return result;
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _response.Dispose();
            _buffer?.Dispose();
        }

        return ValueTask.CompletedTask;
    }
}
