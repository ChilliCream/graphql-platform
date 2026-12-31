using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.ObjectPool;
using Mocha.Middlewares;
using Mocha.Threading;

namespace Mocha.Transport.InMemory.Scheduling;

/// <summary>
/// A hosted background worker that drains due entries from the in-memory scheduled message store and
/// sends them to the transport. It sleeps on the store's dedicated signal until the next entry is due.
/// </summary>
internal sealed class InMemoryScheduledMessageWorker(
    IServiceProvider services,
    IMessagingRuntime runtime,
    IMessagingPools pools,
    InMemoryTransportScheduledMessageStore store,
    TimeProvider timeProvider,
    ILogger<InMemoryScheduledMessageWorker> logger)
    : IMessagingHostedService, IAsyncDisposable
{
    private readonly ObjectPool<DispatchContext> _contextPool = pools.DispatchContext;

#if NET9_0_OR_GREATER
    private readonly Lock _lock = new();
#else
    private readonly object _lock = new();
#endif
    private ContinuousTask? _task;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_task is not null)
            {
                return Task.CompletedTask;
            }

            _task = new ContinuousTask(ProcessAsync);
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        ContinuousTask? task;

        lock (_lock)
        {
            task = _task;
            _task = null;
        }

        if (task is not null)
        {
            await task.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task ProcessAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var now = timeProvider.GetUtcNow();

                if (store.TryTakeDue(now, out var entry))
                {
                    await DispatchAsync(entry, cancellationToken).ConfigureAwait(false);

                    continue;
                }

                var wakeTime = store.NextDueTime() ?? DateTimeOffset.MaxValue;

                await store.Signal
                    .WaitUntilAsync(wakeTime, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Normal shutdown.
            }
        }
    }

    private async Task DispatchAsync(ScheduledEntry entry, CancellationToken cancellationToken)
    {
        var envelope = entry.Envelope;
        var token = InMemoryTransportScheduledMessageStore.TokenPrefix + entry.Id.ToString("D");
        var isReleased = false;
        Exception? failure = null;
        Activity? activity = null;
        DispatchContext? context = null;

        try
        {
            var isReplyOrFault = envelope.Headers?.IsReplyOrFault() ?? false;
            var endpoint = isReplyOrFault
                ? GetReplyDispatchEndpoint(envelope.DestinationAddress)
                : GetDispatchEndpoint(envelope.DestinationAddress);

            if (endpoint is null)
            {
                logger.CouldNotResolveScheduledMessage(entry.Id);

                return;
            }

            var traceparent = envelope.Headers?.Get(MessageHeaders.Traceparent);

            if (!string.IsNullOrEmpty(traceparent))
            {
                var tracestate = envelope.Headers?.Get(MessageHeaders.Tracestate);
                if (ActivityContext.TryParse(traceparent, tracestate, out var parentContext))
                {
                    activity = OpenTelemetry.Source.CreateActivity(
                        "scheduler send",
                        ActivityKind.Client,
                        parentContext);

                    activity?.SetMessageId(envelope.MessageId);

                    activity?.Start();
                }
            }

            context = _contextPool.Get();
            var scope = services.CreateAsyncScope();

            try
            {
                var messageType = runtime.GetMessageType(envelope.MessageType);
                context.Initialize(
                    scope.ServiceProvider,
                    endpoint,
                    runtime,
                    messageType,
                    cancellationToken);
                context.Envelope = envelope;

                runtime.GetDeliveryObservers()?.Report(new(
                    MessageDeliveryKind.ScheduleReleased,
                    context,
                    envelope,
                    Token: token));
                isReleased = true;
                await endpoint.DispatchInternalAsync(context).ConfigureAwait(false);
            }
            finally
            {
                await scope.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            // The worker is shutting down; the in-flight message is lost (in-memory is non-durable).
            failure = ex;
        }
        catch (Exception ex)
        {
            failure = ex;
            activity?.AddException(ex);
            activity?.SetStatus(ActivityStatusCode.Error);
            logger.ScheduledMessageDispatchFailed(entry.Id, ex);
        }
        finally
        {
            if (!isReleased)
            {
                runtime.GetDeliveryObservers()?.Report(
                    new(
                        MessageDeliveryKind.Discarded,
                        Envelope: envelope,
                        Exception: failure,
                        Token: token));
            }

            if (context is not null)
            {
                _contextPool.Return(context);
            }

            activity?.Dispose();
        }
    }

    private DispatchEndpoint? GetReplyDispatchEndpoint(string? destinationAddress)
    {
        try
        {
            if (!Uri.TryCreate(destinationAddress, UriKind.Absolute, out var uri))
            {
                return null;
            }

            return runtime.GetTransport(uri)?.ReplyDispatchEndpoint;
        }
        catch
        {
            return null;
        }
    }

    private DispatchEndpoint? GetDispatchEndpoint(string? destinationAddress)
    {
        try
        {
            if (destinationAddress is null || !Uri.TryCreate(destinationAddress, UriKind.Absolute, out var uri))
            {
                return null;
            }

            return runtime.GetDispatchEndpoint(uri);
        }
        catch
        {
            return null;
        }
    }
}

internal static partial class InMemorySchedulerLogs
{
    [LoggerMessage(
        1,
        LogLevel.Critical,
        "Could not resolve the endpoint for scheduled message {Id}. Message dropped.")]
    public static partial void CouldNotResolveScheduledMessage(this ILogger logger, Guid id);

    [LoggerMessage(2, LogLevel.Error, "Failed to dispatch scheduled message {Id}. Message dropped.")]
    public static partial void ScheduledMessageDispatchFailed(this ILogger logger, Guid id, Exception exception);
}
