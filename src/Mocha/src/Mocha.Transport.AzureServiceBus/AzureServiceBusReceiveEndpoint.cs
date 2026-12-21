using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Transport.AzureServiceBus.Features;

namespace Mocha.Transport.AzureServiceBus;

/// <summary>
/// A receive endpoint that consumes messages from an Azure Service Bus queue. When the queue
/// requires sessions the endpoint runs a <see cref="ServiceBusSessionProcessor"/>; otherwise it
/// runs a <see cref="ServiceBusProcessor"/>. Both paths flow through the same receive middleware
/// pipeline.
/// </summary>
/// <param name="transport">The owning Azure Service Bus transport instance.</param>
public sealed class AzureServiceBusReceiveEndpoint(AzureServiceBusMessagingTransport transport)
    : ReceiveEndpoint<AzureServiceBusReceiveEndpointConfiguration>(transport)
{
    private static readonly TimeSpan s_temporaryResourceCleanupTimeout = TimeSpan.FromSeconds(30);

    private MessageProcessor? _processor;
    private QueueHeartbeat? _heartbeat;
    private ILogger<AzureServiceBusReceiveEndpoint> _logger = null!;
    private int _maxConcurrentCalls = 1;
    private int _prefetchCount;

    /// <summary>
    /// Gets the Azure Service Bus queue this endpoint is consuming from.
    /// </summary>
    public AzureServiceBusQueue Queue { get; private set; } = null!;

    protected override void OnInitialize(
        IMessagingConfigurationContext context,
        AzureServiceBusReceiveEndpointConfiguration configuration)
    {
        if (configuration.QueueName is null)
        {
            throw ThrowHelper.ReceiveEndpointQueueNameRequired();
        }

        _maxConcurrentCalls = configuration.MaxConcurrency ?? ReceiveEndpointConfiguration.Defaults.MaxConcurrency;
        _maxConcurrentCalls = Math.Clamp(_maxConcurrentCalls, 1, 1000);

        // PrefetchCount 0 disables local buffering and fetches messages on demand.
        // Handler concurrency is governed independently by MaxConcurrentCalls.
        _prefetchCount = configuration.PrefetchCount ?? _maxConcurrentCalls * 2;
    }

    protected override void OnComplete(
        IMessagingConfigurationContext context,
        AzureServiceBusReceiveEndpointConfiguration configuration)
    {
        if (configuration.QueueName is null)
        {
            throw ThrowHelper.ReceiveEndpointQueueNameRequired();
        }

        var topology = (AzureServiceBusMessagingTopology)Transport.Topology;

        Queue =
            topology.Queues.FirstOrDefault(q => q.Name == configuration.QueueName)
            ?? throw ThrowHelper.ReceiveEndpointQueueNotFound();

        Source = Queue;

        if (Queue.ForwardTo is not null)
        {
            throw new InvalidOperationException(
                $"Receive endpoint '{Name}' cannot target queue '{Queue.Name}' configured with auto-forwarding "
                    + "(ForwardTo). The broker rejects receivers on an auto-forwarding source. Declare forwarding-only "
                    + "queues with DeclareQueue instead of Queue or Endpoint.");
        }

        if (Queue.RequiresSession != true)
        {
            var sessionOnly = new List<string>();
            if (configuration.MaxConcurrentSessions is not null)
            {
                sessionOnly.Add(nameof(IAzureServiceBusReceiveEndpointDescriptor.MaxConcurrentSessions));
            }
            if (configuration.MaxConcurrentCallsPerSession is not null)
            {
                sessionOnly.Add(nameof(IAzureServiceBusReceiveEndpointDescriptor.MaxConcurrentCallsPerSession));
            }
            if (configuration.SessionIdleTimeout is not null)
            {
                sessionOnly.Add(nameof(IAzureServiceBusReceiveEndpointDescriptor.SessionIdleTimeout));
            }

            if (sessionOnly.Count > 0)
            {
                throw ThrowHelper.ReceiveEndpointHasSessionOnlyOptionsOnNonSessionQueue(
                    Name,
                    Queue.Name,
                    string.Join(", ", sessionOnly));
            }
        }
    }

    /// <summary>
    /// Starts when the messaging runtime activates this endpoint. The endpoint selects and starts
    /// the appropriate session or non-session processor, and starts a heartbeat for queues that
    /// have an idle deletion window configured. If startup fails, it disposes any resources created
    /// during the attempt before propagating the failure.
    /// </summary>
    protected override async ValueTask OnStartAsync(
        IMessagingRuntimeContext context,
        CancellationToken cancellationToken)
    {
        _logger = context.Services.GetRequiredService<ILogger<AzureServiceBusReceiveEndpoint>>();

        try
        {
            if (Queue.RequiresSession == true)
            {
                _processor = MessageProcessor.ForSessionProcessor(CreateSessionProcessor(transport));
            }
            else
            {
                _processor = MessageProcessor.ForProcessor(CreateProcessor(transport));
            }

            await _processor.StartProcessingAsync(cancellationToken).ConfigureAwait(false);

            if (Queue.AutoDeleteOnIdle is { } autoDeleteOnIdle)
            {
                var receiver = transport.ClientManager.CreateReceiver(Queue.Name);
                _heartbeat = new QueueHeartbeat(receiver, autoDeleteOnIdle, _logger, Queue.Name);
            }
        }
        catch
        {
            await _heartbeat.DisposeAsyncSafe().ConfigureAwait(false);
            await _processor.DisposeAsyncSafe().ConfigureAwait(false);

            _heartbeat = null;
            _processor = null;

            throw;
        }
    }

    private ServiceBusProcessor CreateProcessor(AzureServiceBusMessagingTransport asbTransport)
    {
        var maxAutoLockRenewal = Configuration.MaxAutoLockRenewalDuration ?? TimeSpan.FromMinutes(5);

        var options = new ServiceBusProcessorOptions
        {
            MaxConcurrentCalls = _maxConcurrentCalls,
            AutoCompleteMessages = false, // We handle ack/nack in middleware
            ReceiveMode = ServiceBusReceiveMode.PeekLock,
            PrefetchCount = _prefetchCount,
            MaxAutoLockRenewalDuration = maxAutoLockRenewal
        };

        _logger.ReceiveEndpointStarted(Queue.Name, _prefetchCount, _maxConcurrentCalls);

        var processor = asbTransport.ClientManager.CreateProcessor(Queue.Name, options);
        processor.ProcessMessageAsync += async args =>
            await ExecuteAsync(
                    static (ctx, state) => ctx.Features
                        .GetOrSet<AzureServiceBusReceiveFeature>()
                        .SetNonSession(state),
                    args,
                    args.CancellationToken)
                .ConfigureAwait(false);
        processor.ProcessErrorAsync += OnProcessorError;
        return processor;
    }

    private ServiceBusSessionProcessor CreateSessionProcessor(AzureServiceBusMessagingTransport asbTransport)
    {
        var maxAutoLockRenewal = Configuration.MaxAutoLockRenewalDuration ?? TimeSpan.FromMinutes(5);
        var maxSessions = Configuration.MaxConcurrentSessions ?? _maxConcurrentCalls;
        var maxCallsPerSession = Configuration.MaxConcurrentCallsPerSession ?? 1;
        var prefetchCount = Configuration.PrefetchCount ?? maxSessions * maxCallsPerSession * 2;

        var options = new ServiceBusSessionProcessorOptions
        {
            MaxConcurrentSessions = maxSessions,
            MaxConcurrentCallsPerSession = maxCallsPerSession,
            AutoCompleteMessages = false,
            ReceiveMode = ServiceBusReceiveMode.PeekLock,
            PrefetchCount = prefetchCount,
            MaxAutoLockRenewalDuration = maxAutoLockRenewal
        };

        if (Configuration.SessionIdleTimeout is { } idle)
        {
            options.SessionIdleTimeout = idle;
        }

        _logger.SessionReceiveEndpointStarted(Queue.Name, prefetchCount, maxSessions, maxCallsPerSession);

        var sessionProcessor = asbTransport.ClientManager.CreateSessionProcessor(Queue.Name, options);
        sessionProcessor.ProcessMessageAsync += async args =>
            await ExecuteAsync(
                    static (ctx, state) => ctx.Features
                        .GetOrSet<AzureServiceBusReceiveFeature>()
                        .SetSession(state),
                    args,
                    args.CancellationToken)
                .ConfigureAwait(false);
        sessionProcessor.ProcessErrorAsync += OnProcessorError;
        return sessionProcessor;
    }

    /// <summary>
    /// Handles an error reported by either Azure Service Bus processor. A handler cancelled because
    /// the processor is stopping is expected and not logged. Transient errors are logged as warnings
    /// and other errors as failures. Processor retry and connection recovery remain the
    /// responsibility of the Azure Service Bus SDK.
    /// </summary>
    private Task OnProcessorError(ProcessErrorEventArgs args)
    {
        // The SDK reports a handler that threw because the processor is stopping. The pipeline has
        // already abandoned the message, or the SDK abandons it after this handler returns.
        if (args.Exception is OperationCanceledException && args.CancellationToken.IsCancellationRequested)
        {
            return Task.CompletedTask;
        }

        // Transient/recoverable conditions are surfaced as warnings; only unknown faults escalate to error.
        if (IsTransientProcessorError(args.Exception))
        {
            _logger.ProcessorTransientError(args.Exception, args.EntityPath, args.ErrorSource);
        }
        else
        {
            _logger.ProcessorError(args.Exception, args.EntityPath, args.ErrorSource);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Stops when the messaging runtime deactivates this endpoint, then disposes the heartbeat and
    /// processor resources. Disposal is best-effort: a failure while releasing either resource is
    /// logged as a warning and does not fail the stop. For a temporary endpoint, also removes the
    /// Mocha-owned, auto-provisioned forwarding subscriptions that route to this endpoint's queue,
    /// whether or not <paramref name="cancellationToken"/> is canceled and whether or not stopping the
    /// processor fails. Disposing the processor waits for running handlers, also for a handler that
    /// ignores cancellation.
    /// </summary>
    protected override async ValueTask OnStopAsync(
        IMessagingRuntimeContext context,
        CancellationToken cancellationToken)
    {
        try
        {
            if (_processor is not null)
            {
                await _processor.StopProcessingAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The stop no longer waits for the processor. Disposing the processor below ends the processing.
        }
        finally
        {
            if (_heartbeat is not null)
            {
                try
                {
                    await _heartbeat.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.HeartbeatDisposeFailed(ex, Queue.Name);
                }

                _heartbeat = null;
            }

            if (_processor is not null)
            {
                try
                {
                    await _processor.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.ProcessorDisposeFailed(ex, Queue.Name);
                }

                _processor = null;
            }

            if (Configuration.IsTemporary)
            {
                await CleanupTemporaryResourcesAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Removes the temporary resources of this endpoint within a fixed time. A cleanup that
    /// does not complete in time is logged as a warning and does not fail the stop.
    /// </summary>
    private async Task CleanupTemporaryResourcesAsync()
    {
        using var timeout = new CancellationTokenSource(s_temporaryResourceCleanupTimeout);

        try
        {
            await CleanupTemporaryResourcesAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested)
        {
            _logger.TemporaryResourceCleanupTimedOut(ex, Queue.Name, s_temporaryResourceCleanupTimeout);
        }
    }

    /// <summary>
    /// Removes convention forwarding subscriptions for this temporary endpoint. The queue is
    /// removed when no provisioned declared subscriptions remain and all convention cleanup succeeds.
    /// </summary>
    private async Task CleanupTemporaryResourcesAsync(CancellationToken cancellationToken)
    {
        var topology = (AzureServiceBusMessagingTopology)transport.Topology;
        var canDeleteQueue = true;

        foreach (var subscription in Queue.Subscriptions)
        {
            if (!(subscription.AutoProvision ?? topology.AutoProvision))
            {
                continue;
            }

            if (subscription.Origin != TopologyOrigin.Convention)
            {
                canDeleteQueue = false;
                continue;
            }

            try
            {
                await subscription
                    .DeprovisionAsync(transport.ClientManager, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                canDeleteQueue = false;
                _logger.ForwardingSubscriptionCleanupFailed(ex, subscription.Source.Name, subscription.Name);
            }
        }

        if (!canDeleteQueue || !(Queue.AutoProvision ?? topology.AutoProvision))
        {
            return;
        }

        try
        {
            await Queue
                .DeprovisionAsync(transport.ClientManager, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.TemporaryQueueCleanupFailed(ex, Queue.Name);
        }
    }

    private static bool IsTransientProcessorError(Exception exception)
    {
        if (exception is OperationCanceledException)
        {
            return true;
        }

        if (exception is ServiceBusException sbEx)
        {
            return sbEx.Reason
                is ServiceBusFailureReason.ServiceCommunicationProblem
                    or ServiceBusFailureReason.ServiceBusy
                    or ServiceBusFailureReason.ServiceTimeout
                    or ServiceBusFailureReason.MessageLockLost
                    or ServiceBusFailureReason.SessionLockLost;
        }

        return false;
    }
}

internal static partial class Logs
{
    [LoggerMessage(
        LogLevel.Information,
        "Azure Service Bus receive endpoint '{EntityPath}' started (PrefetchCount: {PrefetchCount}, MaxConcurrentCalls: {MaxConcurrentCalls})")]
    public static partial void ReceiveEndpointStarted(
        this ILogger logger,
        string entityPath,
        int prefetchCount,
        int maxConcurrentCalls);

    [LoggerMessage(
        LogLevel.Information,
        "Azure Service Bus session receive endpoint '{EntityPath}' started (PrefetchCount: {PrefetchCount}, MaxConcurrentSessions: {MaxConcurrentSessions}, MaxConcurrentCallsPerSession: {MaxConcurrentCallsPerSession})")]
    public static partial void SessionReceiveEndpointStarted(
        this ILogger logger,
        string entityPath,
        int prefetchCount,
        int maxConcurrentSessions,
        int maxConcurrentCallsPerSession);

    [LoggerMessage(
        LogLevel.Warning,
        "Azure Service Bus processor transient error on entity {EntityPath} (Source: {ErrorSource})")]
    public static partial void ProcessorTransientError(
        this ILogger logger,
        Exception exception,
        string entityPath,
        ServiceBusErrorSource errorSource);

    [LoggerMessage(LogLevel.Error, "Azure Service Bus processor error on entity {EntityPath} (Source: {ErrorSource})")]
    public static partial void ProcessorError(
        this ILogger logger,
        Exception exception,
        string entityPath,
        ServiceBusErrorSource errorSource);

    [LoggerMessage(LogLevel.Warning, "Reply queue keep-alive peek failed for {EntityPath}")]
    public static partial void ReplyQueueKeepAliveFailed(this ILogger logger, Exception exception, string entityPath);

    [LoggerMessage(
        LogLevel.Warning,
        "Failed to delete Azure Service Bus forwarding subscription '{SubscriptionName}' on topic '{TopicName}'")]
    public static partial void ForwardingSubscriptionCleanupFailed(
        this ILogger logger,
        Exception exception,
        string topicName,
        string subscriptionName);

    [LoggerMessage(LogLevel.Warning, "Failed to delete temporary Azure Service Bus queue '{QueueName}'")]
    public static partial void TemporaryQueueCleanupFailed(
        this ILogger logger,
        Exception exception,
        string queueName);

    [LoggerMessage(
        LogLevel.Warning,
        "Deleting the temporary resources of Azure Service Bus queue '{QueueName}' did not complete within {Timeout}")]
    public static partial void TemporaryResourceCleanupTimedOut(
        this ILogger logger,
        Exception exception,
        string queueName,
        TimeSpan timeout);

    [LoggerMessage(
        LogLevel.Warning,
        "Failed to dispose the keep-alive heartbeat for Azure Service Bus queue '{QueueName}'")]
    public static partial void HeartbeatDisposeFailed(
        this ILogger logger,
        Exception exception,
        string queueName);

    [LoggerMessage(
        LogLevel.Warning,
        "Failed to dispose the Azure Service Bus processor for queue '{QueueName}'")]
    public static partial void ProcessorDisposeFailed(
        this ILogger logger,
        Exception exception,
        string queueName);
}
