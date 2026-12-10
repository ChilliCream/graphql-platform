using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace HotChocolate.Fusion.Subscriptions;

/// <summary>
/// A broker session over a <see cref="ResumableEventStreamBrokerHub"/> that honors the resume
/// cursor by replaying the recorded history that follows it, then streams subsequent live events.
/// </summary>
public sealed class ResumableEventStreamBroker(ResumableEventStreamBrokerHub hub) : IEventStreamBroker
{
    private readonly List<Subscription> _subscriptions = [];
    private bool _disposed;

    public async IAsyncEnumerable<EventMessage> SubscribeAsync(
        ISubscriptionFieldContext context,
        string[] topics,
        string? cursor,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var subscription = await StartSubscriptionAsync(
            context,
            topics,
            cursor,
            cancellationToken);

        await foreach (var message in subscription
            .ReadEventsAsync(cancellationToken)
            .WithCancellation(cancellationToken))
        {
            yield return message;
        }
    }

    public ValueTask<IEventStreamSubscription> StartSubscriptionAsync(
        ISubscriptionFieldContext context,
        string[] topics,
        string? cursor,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(topics);
        ArgumentOutOfRangeException.ThrowIfZero(topics.Length);

        for (var i = 0; i < topics.Length; i++)
        {
            ArgumentException.ThrowIfNullOrEmpty(topics[i]);
        }

        var subscription = new Subscription(this, hub, topics);

        lock (_subscriptions)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _subscriptions.Add(subscription);
        }

        for (var i = 0; i < topics.Length; i++)
        {
            hub.Subscribe(topics[i], cursor, subscription.Writer);
        }

        return new ValueTask<IEventStreamSubscription>(subscription);
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        Subscription[] subscriptions;

        lock (_subscriptions)
        {
            if (_disposed)
            {
                return ValueTask.CompletedTask;
            }

            _disposed = true;
            subscriptions = [.. _subscriptions];
            _subscriptions.Clear();
        }

        foreach (var subscription in subscriptions)
        {
            subscription.Close();
        }

        return ValueTask.CompletedTask;
    }

    private void Remove(Subscription subscription)
    {
        lock (_subscriptions)
        {
            _subscriptions.Remove(subscription);
        }
    }

    private sealed class Subscription(
        ResumableEventStreamBroker broker,
        ResumableEventStreamBrokerHub hub,
        string[] topics)
        : IEventStreamSubscription
    {
        private readonly Channel<EventMessage> _channel = Channel.CreateUnbounded<EventMessage>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
        private int _closed;

        public ChannelWriter<EventMessage> Writer => _channel.Writer;

        public async IAsyncEnumerable<EventMessage> ReadEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var message in _channel.Reader
                .ReadAllAsync(cancellationToken)
                .ConfigureAwait(false))
            {
                yield return message;
            }
        }

        public ValueTask DisposeAsync()
        {
            broker.Remove(this);
            Close();
            return ValueTask.CompletedTask;
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1)
            {
                return;
            }

            for (var i = 0; i < topics.Length; i++)
            {
                hub.Unsubscribe(topics[i], _channel.Writer);
            }

            _channel.Writer.TryComplete();

            while (_channel.Reader.TryRead(out var message))
            {
                message.Dispose();
            }
        }
    }
}

/// <summary>
/// Provides <see cref="ResumableEventStreamBroker"/> sessions over a shared hub.
/// </summary>
public sealed class ResumableEventStreamBrokerProvider(ResumableEventStreamBrokerHub hub)
    : IEventStreamBrokerProvider
{
    public IEventStreamBroker Create() => new ResumableEventStreamBroker(hub);
}
