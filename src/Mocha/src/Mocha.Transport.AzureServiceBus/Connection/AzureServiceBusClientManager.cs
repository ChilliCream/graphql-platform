using System.Collections.Concurrent;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;

namespace Mocha.Transport.AzureServiceBus;

/// <summary>
/// Manages the single <see cref="ServiceBusClient"/> (one AMQP connection) and caches
/// <see cref="ServiceBusSender"/> instances per entity path. Also exposes administration
/// operations for topology provisioning.
/// </summary>
public sealed class AzureServiceBusClientManager : IAsyncDisposable
{
    private readonly ServiceBusConnection _connection;
    private readonly ConcurrentDictionary<string, SenderEntry> _senders = new();
    private readonly object _createLock = new();
    private volatile bool _isDisposed;

    /// <summary>
    /// Creates a new client manager from the given transport configuration.
    /// </summary>
    /// <param name="configuration">The transport configuration containing connection settings.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when neither a connection string nor a fully qualified namespace with credential is provided.
    /// </exception>
    public AzureServiceBusClientManager(AzureServiceBusTransportConfiguration configuration)
        : this(ServiceBusConnection.Create(configuration, CreateClientOptions(configuration)))
    {
    }

    /// <summary>
    /// Creates a new client manager from the transport configuration and application services.
    /// </summary>
    /// <param name="configuration">The transport configuration containing connection settings.</param>
    /// <param name="services">The application service provider containing registered Service Bus clients.</param>
    internal AzureServiceBusClientManager(
        AzureServiceBusTransportConfiguration configuration,
        IServiceProvider services)
        : this(ServiceBusConnection.Create(configuration, CreateClientOptions(configuration), services))
    {
    }

    private AzureServiceBusClientManager(ServiceBusConnection connection)
    {
        _connection = connection;
    }

    internal string FullyQualifiedNamespace => _connection.FullyQualifiedNamespace;

    internal bool CanManageTopology => _connection.CanManageTopology;

    private static ServiceBusClientOptions CreateClientOptions(
        AzureServiceBusTransportConfiguration configuration)
    {
        return new ServiceBusClientOptions
        {
            TransportType = configuration.TransportType,
            RetryOptions =
                configuration.RetryOptions
                ?? new ServiceBusRetryOptions
                {
                    MaxRetries = 3,
                    Mode = ServiceBusRetryMode.Exponential,
                    Delay = TimeSpan.FromSeconds(0.8),
                    MaxDelay = TimeSpan.FromMinutes(1)
                }
        };
    }

    /// <summary>
    /// Acquires a cached sender lease. Dispose the lease after the send operation so invalidation
    /// can close a retired AMQP link without racing an operation in progress.
    /// </summary>
    public SenderLease AcquireSender(string entityPath)
    {
        while (true)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);

            if (_senders.TryGetValue(entityPath, out var entry))
            {
                if (entry.TryAcquire())
                {
                    return new SenderLease(entry);
                }

                _senders.TryRemove(new KeyValuePair<string, SenderEntry>(entityPath, entry));
                continue;
            }

            lock (_createLock)
            {
                ObjectDisposedException.ThrowIf(_isDisposed, this);

                entry = _senders.GetOrAdd(
                    entityPath,
                    static (path, connection) => new SenderEntry(connection.CreateSender(path)),
                    _connection);
            }

            if (entry.TryAcquire())
            {
                return new SenderLease(entry);
            }

            _senders.TryRemove(new KeyValuePair<string, SenderEntry>(entityPath, entry));
        }
    }

    /// <summary>
    /// Removes the cached <see cref="ServiceBusSender"/> for <paramref name="entityPath"/> so the
    /// next <see cref="AcquireSender"/> call builds a fresh one against a recreated entity.
    /// The exact failed entry is removed, then disposed after its final lease is released.
    /// </summary>
    /// <param name="entityPath">The queue or topic name whose cached sender should be invalidated.</param>
    /// <param name="entry">The exact cached entry observed by the failed operation.</param>
    internal Task InvalidateSenderAsync(string entityPath, SenderEntry entry)
    {
        if (_isDisposed)
        {
            return Task.CompletedTask;
        }

        _senders.TryRemove(new KeyValuePair<string, SenderEntry>(entityPath, entry));

        return entry.RetireAsync();
    }

    /// <summary>
    /// Creates a new <see cref="ServiceBusProcessor"/> for consuming messages from a queue.
    /// </summary>
    /// <param name="queueName">The queue to consume from.</param>
    /// <param name="options">The processor options controlling concurrency and prefetch.</param>
    /// <returns>A new processor instance.</returns>
    public ServiceBusProcessor CreateProcessor(string queueName, ServiceBusProcessorOptions options)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return _connection.CreateProcessor(queueName, options);
    }

    /// <summary>
    /// Creates a new <see cref="ServiceBusProcessor"/> for consuming messages from a topic subscription.
    /// </summary>
    /// <param name="topicName">The topic name.</param>
    /// <param name="subscriptionName">The subscription name.</param>
    /// <param name="options">The processor options controlling concurrency and prefetch.</param>
    /// <returns>A new processor instance.</returns>
    public ServiceBusProcessor CreateProcessor(
        string topicName,
        string subscriptionName,
        ServiceBusProcessorOptions options)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return _connection.CreateProcessor(topicName, subscriptionName, options);
    }

    /// <summary>
    /// Creates a new <see cref="ServiceBusReceiver"/> for the specified queue. The returned
    /// receiver is fresh on every call (not cached); the caller owns its lifetime and must
    /// dispose it when finished.
    /// </summary>
    /// <param name="queueName">The queue to receive from.</param>
    /// <returns>A new receiver instance.</returns>
    public ServiceBusReceiver CreateReceiver(string queueName)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return _connection.CreateReceiver(queueName);
    }

    /// <summary>
    /// Creates a new <see cref="ServiceBusSessionProcessor"/> for consuming session-bound messages
    /// from a queue.
    /// </summary>
    /// <param name="queueName">The queue to consume from.</param>
    /// <param name="options">The session processor options controlling concurrency, prefetch, and
    /// session-lock renewal.</param>
    /// <returns>A new session processor instance.</returns>
    public ServiceBusSessionProcessor CreateSessionProcessor(
        string queueName,
        ServiceBusSessionProcessorOptions options)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return _connection.CreateSessionProcessor(queueName, options);
    }

    /// <summary>
    /// Provisions a queue using the administration client.
    /// </summary>
    public Task CreateQueueAsync(CreateQueueOptions options, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return _connection.CreateQueueAsync(options, cancellationToken);
    }

    /// <summary>
    /// Provisions a topic using the administration client.
    /// </summary>
    public Task CreateTopicAsync(CreateTopicOptions options, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return _connection.CreateTopicAsync(options, cancellationToken);
    }

    /// <summary>
    /// Provisions a subscription using the administration client.
    /// </summary>
    public Task CreateSubscriptionAsync(CreateSubscriptionOptions options, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return _connection.CreateSubscriptionAsync(options, cancellationToken);
    }

    /// <summary>
    /// Deletes a queue using the administration client.
    /// </summary>
    public Task DeleteQueueAsync(string queueName, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return _connection.DeleteQueueAsync(queueName, cancellationToken);
    }

    /// <summary>
    /// Deletes a subscription using the administration client.
    /// </summary>
    public Task DeleteSubscriptionAsync(string topicName, string subscriptionName, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return _connection.DeleteSubscriptionAsync(topicName, subscriptionName, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        List<Task> disposalTasks;

        lock (_createLock)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;

            disposalTasks = new List<Task>(_senders.Count);
            foreach (var entry in _senders.Values)
            {
                disposalTasks.Add(entry.RetireAsync());
            }

            _senders.Clear();
        }

        await Task.WhenAll(disposalTasks).ConfigureAwait(false);
        await _connection.DisposeAsync().ConfigureAwait(false);
    }

    public sealed class SenderLease : IDisposable
    {
        private SenderEntry? _entry;

        internal SenderLease(SenderEntry entry)
        {
            _entry = entry;
        }

        public ServiceBusSender Sender => Entry.Sender;

        internal SenderEntry Entry => _entry ?? throw new ObjectDisposedException(nameof(SenderLease));

        public void Dispose()
        {
            Interlocked.Exchange(ref _entry, null)?.Release();
        }
    }

    internal sealed class SenderEntry
    {
        private readonly object _sync = new();
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _leaseCount;
        private bool _retired;
        private bool _disposeStarted;

        public SenderEntry(ServiceBusSender sender)
        {
            Sender = sender;
        }

        public ServiceBusSender Sender { get; }

        public bool TryAcquire()
        {
            lock (_sync)
            {
                if (_retired)
                {
                    return false;
                }

                _leaseCount++;
                return true;
            }
        }

        public void Release()
        {
            var dispose = false;
            lock (_sync)
            {
                _leaseCount--;
                dispose = TryBeginDispose();
            }

            if (dispose)
            {
                _ = DisposeSenderAsync();
            }
        }

        public Task RetireAsync()
        {
            var dispose = false;
            lock (_sync)
            {
                _retired = true;
                dispose = TryBeginDispose();
            }

            if (dispose)
            {
                _ = DisposeSenderAsync();
            }

            return _disposed.Task;
        }

        private bool TryBeginDispose()
        {
            if (!_retired || _leaseCount != 0 || _disposeStarted)
            {
                return false;
            }

            _disposeStarted = true;
            return true;
        }

        private async Task DisposeSenderAsync()
        {
            try
            {
                await Sender.DisposeAsync().ConfigureAwait(false);
                _disposed.TrySetResult();
            }
            catch (Exception exception)
            {
                _disposed.TrySetException(exception);
            }
        }
    }
}
