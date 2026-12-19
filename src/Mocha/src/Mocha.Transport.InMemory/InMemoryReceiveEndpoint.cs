using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Configuration.Faults;
using Mocha.Features;
using Mocha.Middlewares;
using Mocha.Threading;

namespace Mocha.Transport.InMemory;

/// <summary>
/// A receive endpoint that consumes messages from an <see cref="InMemoryQueue"/> and dispatches them
/// through the receive middleware pipeline.
/// </summary>
/// <remarks>
/// Message processing uses a <see cref="ChannelProcessor{T}"/> with N concurrent workers
/// (where N = MaxConcurrency) that each read directly from the queue via
/// <see cref="InMemoryQueue.ConsumeAsync"/> and invoke <see cref="ReceiveEndpoint.ExecuteAsync"/>
/// for each envelope. Failed deliveries move to the configured error queue if one exists.
/// </remarks>
public sealed class InMemoryReceiveEndpoint(InMemoryMessagingTransport transport)
    : ReceiveEndpoint<InMemoryReceiveEndpointConfiguration>(transport)
{
    private int _maxDegreeOfParallelism = Environment.ProcessorCount;
    private ChannelProcessor<InMemoryQueueItem>? _processor;
    private InMemoryQueue? _errorQueue;
    private TimeProvider _timeProvider = TimeProvider.System;

    /// <summary>
    /// Gets the in-memory queue this endpoint is consuming from.
    /// </summary>
    public InMemoryQueue Queue { get; private set; } = null!;

    protected override void OnInitialize(
        IMessagingConfigurationContext context,
        InMemoryReceiveEndpointConfiguration configuration)
    {
        if (configuration.QueueName is null)
        {
            throw new InvalidOperationException("Queue name is required");
        }

        _maxDegreeOfParallelism = configuration.MaxConcurrency
            ?? ReceiveEndpointConfiguration.Defaults.MaxConcurrency;
    }

    protected override void OnComplete(
        IMessagingConfigurationContext context,
        InMemoryReceiveEndpointConfiguration configuration)
    {
        if (configuration.QueueName is null)
        {
            throw new InvalidOperationException("Queue name is required");
        }

        var topology = (InMemoryMessagingTopology)Transport.Topology;

        Queue =
            topology.Queues.FirstOrDefault(q => q.Name == configuration.QueueName)
            ?? throw new InvalidOperationException("Queue not found");

        Source = Queue;
    }

    protected override ValueTask OnStartAsync(IMessagingRuntimeContext context, CancellationToken cancellationToken)
    {
        var logger = context.Services.GetRequiredService<ILogger<InMemoryReceiveEndpoint>>();
        _timeProvider = context.Services.GetService<TimeProvider>() ?? TimeProvider.System;

        var errorEndpoint = Features.Get<ReceiveFaultEndpointFeature>()?.Endpoint as InMemoryDispatchEndpoint;
        _errorQueue =
            ReferenceEquals(errorEndpoint?.Transport, transport) && !ReferenceEquals(errorEndpoint?.Queue, Queue)
                ? errorEndpoint?.Queue
                : null;

        _processor = new ChannelProcessor<InMemoryQueueItem>(
            Queue.ConsumeAsync,
            (item, ct) => ProcessMessageAsync(item, logger, ct),
            _maxDegreeOfParallelism);

        return ValueTask.CompletedTask;
    }

    private async Task ProcessMessageAsync(InMemoryQueueItem item, ILogger logger, CancellationToken cancellationToken)
    {
        using var _ = item;
        try
        {
            await ExecuteAsync(
                    static (context, envelope) => context.SetEnvelope(envelope),
                    item.Envelope,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Message processing was cancelled during shutdown.
        }
        catch (Exception ex) when (_errorQueue is { } errorQueue)
        {
            var envelope = WithFault(item.Envelope, ex);
            await errorQueue.SendAsync(envelope, CancellationToken.None).ConfigureAwait(false);
            logger.MessageMovedToErrorQueue(ex, item.Envelope.MessageId, Queue.Name, errorQueue.Name);
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "Error processing message");
        }
    }

    private MessageEnvelope WithFault(MessageEnvelope envelope, Exception exception)
    {
        var faulted = new MessageEnvelope(envelope)
        {
            Headers = envelope.Headers is null ? new Headers() : new Headers(envelope.Headers)
        };
        faulted.Headers.AddFault(FaultInfo.From(Guid.NewGuid(), _timeProvider.GetUtcNow(), exception));
        return faulted;
    }

    protected override async ValueTask OnStopAsync(
        IMessagingRuntimeContext context,
        CancellationToken cancellationToken)
    {
        if (_processor is not null)
        {
            await _processor.DisposeAsync().ConfigureAwait(false);
            _processor = null;
        }

        _errorQueue = null;
    }
}

internal static partial class Logs
{
    [LoggerMessage(
        LogLevel.Error,
        "Message {MessageId} failed outside the fault handling of queue {QueueName} and was moved to error queue "
            + "{ErrorQueueName}.")]
    public static partial void MessageMovedToErrorQueue(
        this ILogger logger,
        Exception exception,
        string? messageId,
        string queueName,
        string errorQueueName);
}
