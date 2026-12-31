using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Mocha.Middlewares;

namespace Mocha.Transport.InMemory;

/// <summary>
/// Represents a InMemory queue entity with its configuration.
/// </summary>
public sealed class InMemoryQueue : TopologyResource<InMemoryQueueConfiguration>, IInMemoryResource
{
    private readonly Channel<InMemoryQueueItem> _channel = Channel.CreateUnbounded<InMemoryQueueItem>();
    private readonly InFlightMessages _undisposed = new();
    private readonly Lock _lock = new();

    private ImmutableArray<InMemoryBinding> _bindings = [];
    private InMemoryMessagingTransport? _transport;
    private int _receivers;

    /// <summary>
    /// Gets the name that uniquely identifies this queue within the topology.
    /// </summary>
    public string Name { get; private set; } = null!;

    /// <summary>
    /// Gets the bindings that route messages into this queue.
    /// </summary>
    public ImmutableArray<InMemoryBinding> Bindings => _bindings;

    protected override void OnInitialize(InMemoryQueueConfiguration configuration)
    {
        Name = configuration.Name!;
        _transport = (Topology as InMemoryMessagingTopology)?.MessagingTransport;
    }

    protected override void OnComplete(InMemoryQueueConfiguration configuration)
    {
        var address = new UriBuilder(Topology.Address);
        address.Path = Path.Combine(address.Path, "q", configuration.Name!);
        Address = address.Uri;
    }

    internal void AddBinding(InMemoryBinding binding)
    {
        ImmutableInterlocked.Update(ref _bindings, (current) => current.Add(binding));
    }

    internal void RemoveBinding(InMemoryBinding binding)
    {
        ImmutableInterlocked.Update(ref _bindings, (current) => current.Remove(binding));
    }

    /// <summary>
    /// Enqueues a message envelope into this queue for consumption by a receive endpoint.
    /// </summary>
    /// <param name="envelope">The message envelope to enqueue.</param>
    /// <param name="cancellationToken">A token to cancel the write operation.</param>
    /// <returns>A task that completes when the envelope has been written to the internal channel.</returns>
    public ValueTask SendAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled(cancellationToken);
        }

        var item = InMemoryQueueItem.Create(envelope);

        if (_transport is { Observers: { } observers } transport && transport.ReportsEnqueued(this))
        {
            item.EnqueuedReported = true;
            observers.Report(
                new(MessageDeliveryKind.Enqueued, Envelope: item.Envelope, Address: Address)
                {
                    DeliveryId = item.DeliveryId,
                    Broker = transport.Broker
                });
        }

        // Counted and written as one step, so that a drop finds in the channel every item it waits
        // for.
        lock (_lock)
        {
            item.Undisposed = _undisposed.Add();
            return _channel.Writer.WriteAsync(item, CancellationToken.None);
        }
    }

    internal bool HasReceiver => Volatile.Read(ref _receivers) > 0;

    internal void AddReceiver() => Interlocked.Increment(ref _receivers);

    internal void RemoveReceiver() => Interlocked.Decrement(ref _receivers);

    /// <summary>
    /// Removes the queued items.
    /// </summary>
    /// <returns>
    /// A task that completes when the items that a consumer had already taken are disposed.
    /// </returns>
    internal Task DropQueuedItems(MessageDeliveryObservers? observers)
    {
        Task disposed;

        lock (_lock)
        {
            disposed = _undisposed.WaitForCurrentAsync();
        }

        while (_channel.Reader.TryRead(out var item))
        {
            using (item)
            {
                if (item.EnqueuedReported)
                {
                    observers?.Report(
                        new(
                            MessageDeliveryKind.SettlementSkipped,
                            Envelope: item.Envelope,
                            Address: Address)
                        {
                            DeliveryId = item.DeliveryId,
                            Broker = _transport?.Broker
                        });
                }
            }
        }

        return disposed;
    }

    /// <summary>
    /// Returns an async stream of queued items, blocking until new messages arrive or cancellation is requested.
    /// </summary>
    /// <param name="cancellationToken">A token to stop consuming.</param>
    /// <returns>An async enumerable of <see cref="InMemoryQueueItem"/> instances that must be disposed after processing.</returns>
    public async IAsyncEnumerable<InMemoryQueueItem> ConsumeAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (await _channel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
        {
            // A cancelled reader takes no further item. Otherwise a stopped endpoint takes and
            // drops messages that are meant for the next reader of the queue.
            while (!cancellationToken.IsCancellationRequested
                && _channel.Reader.TryRead(out var item))
            {
                yield return item;
            }
        }
    }
}

/// <summary>
/// Wraps a message envelope together with its pooled buffer for zero-copy in-memory transfer.
/// </summary>
/// <remarks>
/// The underlying byte buffer is rented from <see cref="ArrayPool{T}"/> and
/// must be returned by calling <see cref="Dispose"/>. Failing to dispose will cause pool exhaustion.
/// </remarks>
public class InMemoryQueueItem : IDisposable
{
    private readonly byte[] _buffer;
    private readonly MessageEnvelope _envelope;

    /// <summary>
    /// Creates a new queue item backed by the given envelope and pooled buffer.
    /// </summary>
    /// <param name="envelope">The message envelope whose body references <paramref name="buffer"/>.</param>
    /// <param name="buffer">A rented byte array that backs the envelope body and will be returned on dispose.</param>
    public InMemoryQueueItem(MessageEnvelope envelope, byte[] buffer)
    {
        _envelope = envelope;
        _buffer = buffer;
    }

    /// <summary>
    /// Gets the message envelope carried by this queue item.
    /// </summary>
    public MessageEnvelope Envelope => _envelope;

    internal bool EnqueuedReported { get; set; }

    internal string DeliveryId { get; } = Guid.NewGuid().ToString("D");

    internal InFlightMessages.Generation? Undisposed { get; set; }

    /// <summary>
    /// Returns the rented buffer to the shared array pool.
    /// </summary>
    public void Dispose()
    {
        ArrayPool<byte>.Shared.Return(_buffer);
        Undisposed?.Release();
        Undisposed = null;
    }

    /// <summary>
    /// Creates a new <see cref="InMemoryQueueItem"/> by copying the envelope body into a pooled buffer.
    /// </summary>
    /// <param name="envelope">The source envelope whose body will be copied.</param>
    /// <returns>A new queue item that owns the pooled buffer; the caller must dispose it after use.</returns>
    public static InMemoryQueueItem Create(MessageEnvelope envelope)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(envelope.Body.Length);
        envelope.Body.CopyTo(buffer);
        return new InMemoryQueueItem(
            new MessageEnvelope(envelope) { Body = buffer.AsMemory()[..envelope.Body.Length] },
            buffer);
    }
}
