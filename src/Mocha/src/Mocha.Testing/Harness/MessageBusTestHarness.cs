using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Testing;

/// <summary>
/// The test harness of one host. Add it with
/// <see cref="MessageBusTestHarnessServiceCollectionExtensions.AddMessageBusTestHarness"/> and
/// get it from the container of the host.
/// </summary>
public sealed class MessageBusTestHarness
{
    private readonly IServiceProvider _services;

    // The runtime is built on first use, so it is not resolved here.
    internal MessageBusTestHarness(IServiceProvider services)
    {
        _services = services;
    }

    /// <summary>
    /// Starts the message bus and its messaging workers, for a bare service container only. A real
    /// host starts the bus itself. Disposing the container stops what this call started.
    /// </summary>
    /// <param name="cancellationToken">Cancels the start.</param>
    /// <exception cref="InvalidOperationException">The message bus is already running.</exception>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var runtime = _services.GetRequiredService<IMessagingRuntime>();
        if (runtime is MessagingRuntime { IsStarted: true })
        {
            throw ThrowHelper.MessageBusAlreadyRunning();
        }

        var workers = _services.GetMessagingHostedServices(MessagingWorkers.All).ToArray();

        // Resolved after the workers, so the container disposes it first and it can stop them.
        var lifetime = _services.GetRequiredService<HarnessBusLifetime>();
        await lifetime.StartAsync(workers, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits until the host has no messaging work left: nothing queued, running, due, or committed
    /// to the outbox and unsent. A message scheduled for later and a retry delay on a test clock do
    /// not count.
    /// </summary>
    /// <remarks>
    /// Work that a handler starts outside messaging and does not await is not seen. Only the token
    /// ends the wait for a host that stays busy.
    /// </remarks>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="MessageBusTestHarnessException">
    /// A transport does not report its queue deliveries, or a request was sent that nothing in the
    /// host can answer.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The token was cancelled while the host was busy. The message lists the pending work.
    /// </exception>
    public async Task WaitUntilIdleAsync(CancellationToken cancellationToken)
    {
        ThrowIfQueueDeliveriesAreNotReported("harness.WaitUntilIdleAsync");

        await _services
            .GetRequiredService<HarnessRecorder>()
            .WaitUntilIdleAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The messages that the application published and that left the host.
    /// </summary>
    /// <typeparam name="T">A type that the messages are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, or a transport does not report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Published<T>> Published<T>()
        => ReadPublished<T>($"harness.Published<{MessageTypeName.Format(typeof(T))}>");

    /// <summary>
    /// The messages that the application sent and that left the host.
    /// </summary>
    /// <typeparam name="T">A type that the messages are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, or a transport does not report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Sent<T>> Sent<T>()
        => ReadSent<T>($"harness.Sent<{MessageTypeName.Format(typeof(T))}>");

    /// <summary>
    /// The requests that the application sent and that left the host.
    /// </summary>
    /// <typeparam name="T">A type that the requests are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, or a transport does not report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Requested<T>> Requested<T>()
        => ReadRequested<T>($"harness.Requested<{MessageTypeName.Format(typeof(T))}>");

    /// <summary>
    /// The messages that the application scheduled. They are in no other outgoing list, and they
    /// stay after their delivery.
    /// </summary>
    /// <typeparam name="T">A type that the messages are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, or a transport does not report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Scheduled<T>> Scheduled<T>()
        => ReadScheduled<T>($"harness.Scheduled<{MessageTypeName.Format(typeof(T))}>");

    /// <summary>
    /// The replies that the application gave to requests and that left the host, by the type of the
    /// reply. The acknowledgements of the bus are not among them.
    /// </summary>
    /// <typeparam name="T">A type that the replies are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, or a transport does not report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Replied<T>> Replied<T>()
        => ReadReplied<T>($"harness.Replied<{MessageTypeName.Format(typeof(T))}>");

    /// <summary>
    /// The entries of <see cref="Published{T}"/> for every message type.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, or a transport does not report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Published<object>> Published()
        => ReadPublished<object>("harness.Published");

    /// <summary>
    /// The entries of <see cref="Sent{T}"/> for every message type.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, or a transport does not report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Sent<object>> Sent()
        => ReadSent<object>("harness.Sent");

    /// <summary>
    /// The entries of <see cref="Requested{T}"/> for every message type.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, or a transport does not report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Requested<object>> Requested()
        => ReadRequested<object>("harness.Requested");

    /// <summary>
    /// The entries of <see cref="Scheduled{T}"/> for every message type.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, or a transport does not report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Scheduled<object>> Scheduled()
        => ReadScheduled<object>("harness.Scheduled");

    /// <summary>
    /// The entries of <see cref="Replied{T}"/> for every message type.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, or a transport does not report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Replied<object>> Replied()
        => ReadReplied<object>("harness.Replied");

    /// <summary>
    /// Refuses a call that needs to see every queue delivery, on a transport that does not report
    /// them.
    /// </summary>
    internal void ThrowIfQueueDeliveriesAreNotReported(string call)
    {
        foreach (var transport in _services.GetRequiredService<IMessagingRuntime>().Transports)
        {
            if (!transport.ReportsQueueDeliveries)
            {
                throw ThrowHelper.QueueDeliveriesNotReported(call, transport.Name);
            }
        }
    }

    private Published<T>[] ReadPublished<T>(string call)
        => Read<T, Published<T>>(
            OutgoingKind.Published,
            call,
            static (message, sent) => new(message, sent.Envelope, ViaOutbox: false));

    private Sent<T>[] ReadSent<T>(string call)
        => Read<T, Sent<T>>(
            OutgoingKind.Sent,
            call,
            static (message, sent) => new(message, sent.Envelope, ViaOutbox: false));

    private Requested<T>[] ReadRequested<T>(string call)
        => Read<T, Requested<T>>(
            OutgoingKind.Requested,
            call,
            static (message, sent) => new(message, sent.Envelope));

    private Scheduled<T>[] ReadScheduled<T>(string call)
        => Read<T, Scheduled<T>>(
            OutgoingKind.Scheduled,
            call,
            static (message, sent)
                => new(message, sent.Envelope, sent.Envelope.ScheduledTime!.Value));

    private Replied<T>[] ReadReplied<T>(string call)
        => Read<T, Replied<T>>(
            OutgoingKind.Replied,
            call,
            static (message, sent) => new(message, sent.Envelope));

    private TEntry[] Read<T, TEntry>(
        OutgoingKind kind,
        string call,
        Func<T, OutgoingMessage, TEntry> entry)
    {
        ThrowIfQueueDeliveriesAreNotReported(call);

        var entries = new List<TEntry>();
        foreach (var sent in _services.GetRequiredService<HarnessRecorder>().Outgoing(kind, call))
        {
            if (sent.Message is T message)
            {
                entries.Add(entry(message, sent));
            }
        }

        return [.. entries];
    }
}
