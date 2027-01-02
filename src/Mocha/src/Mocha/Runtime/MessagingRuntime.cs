using System.Collections.Immutable;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Mocha.Middlewares;

namespace Mocha;

/// <summary>
/// Concrete implementation of <see cref="IMessagingRuntime"/> that holds the fully configured state
/// of the messaging bus, including transports, consumers, routers, and message type registrations.
/// </summary>
/// <remarks>
/// Created once during host startup and shared across all bus operations for the lifetime of the host.
/// Starting the runtime starts all registered transports in sequence, and each transport starts the
/// receive endpoints that <see cref="IReadOnlyMessagingOptions.RuntimeMode"/> requires.
/// </remarks>
/// <param name="services">The root service provider for the messaging host.</param>
/// <param name="options">Read-only messaging configuration options.</param>
/// <param name="naming">Naming conventions used to derive queue, exchange, and endpoint names.</param>
/// <param name="conventions">Registry of conventions applied during configuration and routing.</param>
/// <param name="consumers">The set of all registered consumer definitions.</param>
/// <param name="transports">The ordered list of configured transports (e.g., RabbitMQ, in-memory).</param>
/// <param name="messages">Registry that maps CLR types to <see cref="MessageType"/> metadata.</param>
/// <param name="host">Information about the current host instance (machine name, process ID, etc.).</param>
/// <param name="router">Router that resolves outbound message types to dispatch endpoints.</param>
/// <param name="endpointRouter">Router that resolves or creates dispatch endpoints by URI address.</param>
/// <param name="features">Feature collection shared across the runtime scope.</param>
public sealed partial class MessagingRuntime(
    IServiceProvider services,
    IReadOnlyMessagingOptions options,
    IBusNamingConventions naming,
    IConventionRegistry conventions,
    ImmutableHashSet<Consumer> consumers,
    ImmutableArray<MessagingTransport> transports,
    IMessageTypeRegistry messages,
    IHostInfo host,
    IMessageRouter router,
    IEndpointRouter endpointRouter,
    IFeatureCollection features) : IMessagingRuntime, IAsyncDisposable
{
    // Held while the messages are cleared and while a consumer is added or removed.
    private readonly SemaphoreSlim _endpointsLock = new(1, 1);
    // Guards _stop.
    private readonly Lock _stopLock = new();
    // The stop of the current call chain, when the chain is part of a running stop.
    private readonly AsyncLocal<SharedStop?> _enclosingStop = new();
    private SharedStop? _stop;
    private volatile bool _stopped;
    private bool _disposed;

    /// <inheritdoc />
    public IServiceProvider Services => services;

    internal MessageDeliveryObservers? DeliveryObservers { get; } = services.GetService<MessageDeliveryObservers>();

    /// <inheritdoc />
    public IBusNamingConventions Naming => naming;

    /// <inheritdoc />
    public IMessageTypeRegistry Messages => messages;

    /// <inheritdoc />
    public IMessageRouter Router => router;

    /// <inheritdoc />
    public IEndpointRouter Endpoints => endpointRouter;

    /// <inheritdoc />
    public IHostInfo Host => host;

    /// <inheritdoc />
    public IConventionRegistry Conventions => conventions;

    /// <inheritdoc />
    public ImmutableHashSet<Consumer> Consumers => consumers;

    /// <inheritdoc />
    public ImmutableArray<MessagingTransport> Transports => transports;

    /// <inheritdoc />
    public IFeatureCollection Features => features;

    /// <inheritdoc />
    public IReadOnlyMessagingOptions Options => options;
    private MessageBusChangeTokenSource? _changeTokenSource;
    private MessageBusChangeTokenSource ChangeTokenSource => _changeTokenSource ??= new MessageBusChangeTokenSource(this);

    /// <inheritdoc />
    public MessageBusDescription Description => ChangeTokenSource.Description;

    /// <inheritdoc />
    public IChangeToken GetChangeToken() => ChangeTokenSource.GetChangeToken();

    /// <inheritdoc />
    public DispatchEndpoint GetSendEndpoint(MessageType messageType)
    {
        return router.GetEndpoint(this, messageType, OutboundRouteKind.Send);
    }

    /// <inheritdoc />
    public DispatchEndpoint GetPublishEndpoint(MessageType messageType)
    {
        return router.GetEndpoint(this, messageType, OutboundRouteKind.Publish);
    }

    /// <inheritdoc />
    public DispatchEndpoint GetDispatchEndpoint(Uri address)
    {
        return endpointRouter.GetOrCreate(this, address);
    }

    /// <inheritdoc />
    public MessageType GetMessageType(Type type)
    {
        return messages.GetOrAdd(this, type);
    }

    /// <inheritdoc />
    public MessageType? GetMessageType(string? identity)
    {
        return identity is not null ? messages.GetMessageType(identity) : null;
    }

    /// <inheritdoc />
    public MessagingTransport? GetTransport(Uri address)
    {
        return transports.FirstOrDefault(t => t.Schema == address.Scheme);
    }

    /// <inheritdoc />
    public async ValueTask ClearMessagesAsync(CancellationToken cancellationToken)
    {
        await _endpointsLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            foreach (var transport in transports)
            {
                if (transport is { IsStarted: true, CanClearMessages: false })
                {
                    throw ThrowHelper.TransportCannotClearMessages(transport.Name);
                }
            }

            var endpoints = transports.SelectMany(static t => t.ReceiveEndpoints).ToArray();
            var cancellation = Task.WhenAll(
                Array.ConvertAll(endpoints, static e => e.BeginDiscardAsync()));

            try
            {
                try
                {
                    await cancellation.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception) when (cancellation.IsFaulted)
                {
                    // A callback of a handler threw. The handlers are cancelled all the same.
                    services
                        .GetRequiredService<ILogger<MessagingRuntime>>()
                        .CancellationCallbackFailed(cancellation.Exception);
                }

                await WaitForDeliveriesAsync(endpoints, cancellationToken).ConfigureAwait(false);

                // Each step only feeds the ones after it, so one pass removes everything.
                foreach (var store in GetPendingMessageStores())
                {
                    await store.ClearAsync(cancellationToken).ConfigureAwait(false);
                }

                foreach (var transport in transports)
                {
                    if (transport.IsStarted)
                    {
                        await transport.ClearMessagesAsync(cancellationToken).ConfigureAwait(false);
                    }
                }

                await WaitForDeliveriesAsync(endpoints, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                foreach (var endpoint in endpoints)
                {
                    endpoint.EndDiscard();
                }
            }
        }
        finally
        {
            _endpointsLock.Release();
        }
    }

    private static async ValueTask WaitForDeliveriesAsync(
        ReceiveEndpoint[] endpoints,
        CancellationToken cancellationToken)
    {
        foreach (var endpoint in endpoints)
        {
            await endpoint.WaitForDeliveriesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private IEnumerable<IPendingMessageStore> GetPendingMessageStores()
    {
        var applicationServices = services
            .GetRequiredService<IRootServiceProviderAccessor>()
            .ServiceProvider;

        return services
            .GetServices<IPendingMessageStore>()
            .Concat(applicationServices.GetServices<IPendingMessageStore>())
            .OrderBy(static store => store.Order);
    }

    /// <summary>
    /// Indicates whether all transports have been started and the runtime is accepting operations.
    /// </summary>
    public bool IsStarted { get; private set; }

    /// <summary>
    /// Starts all registered transports and the receive endpoints that <see cref="IReadOnlyMessagingOptions.RuntimeMode"/>
    /// requires, enabling message consumption.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the startup sequence.</param>
    /// <exception cref="InvalidOperationException">Thrown if the runtime has been stopped.</exception>
    public async ValueTask StartAsync(CancellationToken cancellationToken)
    {
        if (_stopped)
        {
            throw ThrowHelper.RuntimeStopped();
        }

        if (IsStarted)
        {
            return;
        }

        foreach (var transport in transports)
        {
            await transport.StartAsync(this, cancellationToken).ConfigureAwait(false);
        }

        IsStarted = true;
    }

    /// <summary>
    /// Stops the started transports so their receive endpoints stop consuming messages. A stopped
    /// runtime cannot be started again, and a transport that fails to stop does not prevent the
    /// others from stopping; the first failure is rethrown.
    /// </summary>
    /// <remarks>
    /// Calls that overlap share one stop and its result.
    /// </remarks>
    /// <param name="cancellationToken">
    /// A token to cancel the shutdown operations. Canceling it cancels the stop for all callers that
    /// share it.
    /// </param>
    public async ValueTask StopAsync(CancellationToken cancellationToken)
    {
        _stopped = true;

        // A call from within the running stop would wait for itself, so it does not join.
        if (_enclosingStop.Value is { Completion.Task.IsCompleted: false } enclosingStop)
        {
            // The running stop waits for this call, so what cancels that stop cancels it too.
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                enclosingStop.Cancellation.Token);
            await StopTransportsAsync(linked.Token).ConfigureAwait(false);
            return;
        }

        SharedStop stop;
        bool isFirst;

        lock (_stopLock)
        {
            // A stop that has ended is not joined, so that a later call tries again.
            isFirst = _stop is null or { Completion.Task.IsCompleted: true };

            if (isFirst)
            {
                _stop = new SharedStop();
            }

            stop = _stop!;
        }

        // CancelAsync, so that the callbacks of the stop do not run on the caller that cancels.
        var registration = cancellationToken.UnsafeRegister(
            static state => _ = ((CancellationTokenSource)state!).CancelAsync(),
            stop.Cancellation);
        await using var registrationDisposal = registration.ConfigureAwait(false);

        if (isFirst)
        {
            await RunStopAsync(stop).ConfigureAwait(false);
        }

        await stop.Completion.Task.ConfigureAwait(false);
    }

    private async Task RunStopAsync(SharedStop stop)
    {
        _enclosingStop.Value = stop;

        try
        {
            await StopTransportsAsync(stop.Cancellation.Token).ConfigureAwait(false);
            stop.Completion.SetResult();
        }
        catch (Exception ex)
        {
            stop.Completion.SetException(ex);
        }
    }

    private async ValueTask StopTransportsAsync(CancellationToken cancellationToken)
    {
        ExceptionDispatchInfo? failure = null;

        foreach (var transport in transports)
        {
            if (!transport.IsStarted)
            {
                continue;
            }

            try
            {
                await transport.StopAsync(this, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        IsStarted = false;
        failure?.Throw();
    }

    /// <summary>
    /// Stops the runtime with cancellation requested, then disposes the consumers and transports.
    /// All cleanup is attempted, and the first failure other than stop cancellation or a previously reported
    /// stop failure is rethrown.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var wasStopped = _stopped;
        ExceptionDispatchInfo? failure = null;

        try
        {
            await StopAsync(new CancellationToken(canceled: true)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Disposal cancels any remaining graceful shutdown work.
        }
        catch (Exception ex)
        {
            if (!wasStopped)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        }

        foreach (var consumer in consumers)
        {
            try
            {
                await consumer.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        foreach (var transport in transports)
        {
            try
            {
                await transport.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        _changeTokenSource?.Dispose();
        failure?.Throw();
    }

    private sealed class SharedStop
    {
        public TaskCompletionSource Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationTokenSource Cancellation { get; } = new();
    }
}

internal static partial class MessagingRuntimeLogs
{
    [LoggerMessage(
        LogLevel.Error,
        "A cancellation callback of a handler failed while the messages of the bus were cleared.")]
    public static partial void CancellationCallbackFailed(this ILogger logger, Exception exception);
}
