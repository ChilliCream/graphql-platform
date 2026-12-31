using System.Diagnostics.CodeAnalysis;
using Mocha.Middlewares;
using Mocha.Scheduling;

namespace Mocha.Transport.InMemory.Scheduling;

/// <summary>
/// An in-process <see cref="IScheduledMessageStore"/> for the in-memory transport. Holds scheduled
/// envelopes ordered by due time and signals a dedicated worker when the earliest due time changes.
/// </summary>
internal sealed class InMemoryTransportScheduledMessageStore(TimeProvider timeProvider)
    : IScheduledMessageStore, IDisposable
{
    /// <summary>
    /// The opaque-token prefix identifying scheduling tokens owned by this store.
    /// </summary>
    public const string TokenPrefix = "in-memory-transport:";

    private readonly Lock _lock = new();
    private readonly SortedSet<ScheduledEntry> _ordered = [with(ScheduledEntryComparer.Instance)];
    private readonly Dictionary<Guid, ScheduledEntry> _byId = [];
    private readonly InFlightMessages _taken = new();
    private readonly MessageBusSchedulerSignal _signal = new(timeProvider);

    /// <summary>
    /// Gets the dedicated signal the worker waits on. Not the shared scheduler singleton.
    /// </summary>
    public ISchedulerSignal Signal => _signal;

    public ValueTask<string> PersistAsync(IDispatchContext context, CancellationToken cancellationToken)
    {
        if (context.Envelope is not { } envelope)
        {
            throw new InvalidOperationException(
                "The dispatch context does not carry a serialized envelope.");
        }

        if (context.ScheduledTime is not { } scheduledTime)
        {
            throw new InvalidOperationException(
                "The dispatch context does not carry a scheduled time.");
        }

        // A reply endpoint takes its target from the destination address of the envelope.
        var endpointAddress = context.Endpoint.Kind == DispatchEndpointKind.Reply
            ? null
            : context.Endpoint.Address;
        var token = Add(envelope, scheduledTime, endpointAddress);

        return new ValueTask<string>(token);
    }

    /// <summary>
    /// Deep-copies the envelope and stores it under a new token. The stored copy is independent of
    /// the caller's envelope, so mutating the original body or headers afterward does not affect it.
    /// A <c>null</c> endpoint address releases the message as a reply.
    /// </summary>
    public string Add(MessageEnvelope envelope, DateTimeOffset scheduledTime, Uri? endpointAddress)
    {
        var id = Guid.NewGuid();
        var copy = MessageEnvelope.CopyWithOwnedBody(envelope);
        var entry = new ScheduledEntry(id, copy, scheduledTime, endpointAddress);

        lock (_lock)
        {
            _ordered.Add(entry);
            _byId[id] = entry;
        }

        _signal.Notify(scheduledTime);

        return TokenPrefix + id.ToString("D");
    }

    public ValueTask<bool> CancelAsync(string token, CancellationToken cancellationToken)
    {
        if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal)
            || !Guid.TryParse(token.AsSpan(TokenPrefix.Length), out var id))
        {
            return new ValueTask<bool>(false);
        }

        lock (_lock)
        {
            if (_byId.Remove(id, out var entry))
            {
                _ordered.Remove(entry);

                return new ValueTask<bool>(true);
            }
        }

        return new ValueTask<bool>(false);
    }

    /// <summary>
    /// Atomically removes and returns the earliest entry whose scheduled time is at or before
    /// <paramref name="now"/>, if any. The caller releases <see cref="ScheduledEntry.Taken"/> once
    /// it has sent or given up the entry.
    /// </summary>
    public bool TryTakeDue(DateTimeOffset now, [NotNullWhen(true)] out ScheduledEntry? entry)
    {
        lock (_lock)
        {
            if (_ordered.Count > 0)
            {
                var min = _ordered.Min!;

                if (min.ScheduledTime <= now)
                {
                    _ordered.Remove(min);
                    _byId.Remove(min.Id);
                    min.Taken = _taken.Add();
                    entry = min;

                    return true;
                }
            }
        }

        entry = null;

        return false;
    }

    /// <summary>
    /// Removes every entry.
    /// </summary>
    /// <returns>
    /// A task that completes when the entries that were already taken are released.
    /// </returns>
    public Task ClearAsync()
    {
        lock (_lock)
        {
            _ordered.Clear();
            _byId.Clear();

            return _taken.WaitForCurrentAsync();
        }
    }

    /// <summary>
    /// Gets the earliest scheduled time currently held, or <c>null</c> if the store is empty.
    /// </summary>
    public DateTimeOffset? NextDueTime()
    {
        lock (_lock)
        {
            return _ordered.Count > 0 ? _ordered.Min!.ScheduledTime : null;
        }
    }

    public void Dispose()
    {
        _signal.Dispose();
    }
}

/// <summary>
/// A scheduled envelope held by the in-memory store.
/// </summary>
internal sealed class ScheduledEntry(
    Guid id,
    MessageEnvelope envelope,
    DateTimeOffset scheduledTime,
    Uri? endpointAddress)
{
    public Guid Id { get; } = id;

    public MessageEnvelope Envelope { get; } = envelope;

    public DateTimeOffset ScheduledTime { get; } = scheduledTime;

    /// <summary>
    /// Gets the address of the dispatch endpoint that sends the message, or <c>null</c> for a reply.
    /// </summary>
    public Uri? EndpointAddress { get; } = endpointAddress;

    /// <summary>
    /// Gets or sets the count that holds the entry while it is taken from the store and not yet
    /// sent.
    /// </summary>
    public InFlightMessages.Generation? Taken { get; set; }
}

/// <summary>
/// Orders entries by scheduled time, then by ID, so distinct entries with the same due time coexist
/// in the <see cref="SortedSet{T}"/> (a total order is required, otherwise adds are dropped).
/// </summary>
internal sealed class ScheduledEntryComparer : IComparer<ScheduledEntry>
{
    public static readonly ScheduledEntryComparer Instance = new();

    public int Compare(ScheduledEntry? x, ScheduledEntry? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        var byTime = x.ScheduledTime.CompareTo(y.ScheduledTime);

        return byTime != 0 ? byTime : x.Id.CompareTo(y.Id);
    }
}
