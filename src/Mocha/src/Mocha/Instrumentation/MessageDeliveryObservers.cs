using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Middlewares;

namespace Mocha;

internal sealed partial class MessageDeliveryObservers(
    IMessageDeliveryObserver[] observers,
    IHostInfo host,
    ILogger<MessageDeliveryObservers> logger)
{
    /// <summary>
    /// Reports the event to the observers. An event of a batch is reported once for each message
    /// of the batch, with the context of that message.
    /// </summary>
    public void Report(in MessageDeliveryEvent delivery)
    {
        if (delivery.Context is not IBatchConsumeContext batch)
        {
            // A message that waits for its batch has no attempt. A number in its context is that
            // of a consumer that ran before.
            var attempt = delivery.Kind is MessageDeliveryKind.BatchWaiting
                ? null
                : delivery.Context?.Features.Get<RetryFeature>()?.CurrentAttempt;
            Notify(delivery, delivery.Attempt ?? ToAttempt(attempt));
            return;
        }

        var batchAttempt = batch.Features.Get<RetryFeature>()?.CurrentAttempt ?? 0;

        for (var i = 0; i < batch.Message.Count; i++)
        {
            var message = ((IConsumeContextWrapper)batch.Message.GetContext(i)).Inner;

            Notify(
                delivery with { Context = message, Envelope = message.Envelope },
                ToAttempt(RedeliveryExecutor.GetMessageAttempt(message, batchAttempt)));
        }
    }

    private void Notify(in MessageDeliveryEvent delivery, int? attempt)
    {
        var features = delivery.Context?.Features;
        var isStored =
            delivery.Kind is MessageDeliveryKind.Scheduled or MessageDeliveryKind.Enqueued
            && !string.IsNullOrEmpty(delivery.Token);
        var reported = delivery with
        {
            Host = delivery.Host ?? host,
            Consumer = delivery.Consumer ?? GetConsumer(features),
            Attempt = attempt,
            DeliveryId = delivery.DeliveryId ?? features?.Get<ReceiveDeliveryFeature>()?.DeliveryId,
            IsDeliveryIdCreatedOnReceive = delivery.IsDeliveryIdCreatedOnReceive
                || features?.Get<ReceiveDeliveryFeature>()?.IsDeliveryIdCreatedOnReceive is true,
            Sender = delivery.Sender ?? GetSender(delivery.Context),
            Parked = delivery.Parked ?? (isStored ? GetStoredKind(delivery.Envelope) : null),
            DueTime = delivery.DueTime ?? (isStored ? delivery.Envelope?.ScheduledTime : null)
        };

        foreach (var observer in observers)
        {
            try
            {
                observer.OnDelivery(reported);
            }
            catch (Exception ex)
            {
                LogObserverFailed(logger, ex, delivery.Kind);
            }
        }
    }

    public async ValueTask InvokeAsync(IConsumeContext context, ConsumerDelegate consume)
    {
        Report(new(MessageDeliveryKind.HandlerStarted, context, context.Envelope));
        try
        {
            await consume(context).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Report(new(MessageDeliveryKind.HandlerFailed, context, context.Envelope, ex));
            throw;
        }

        Report(new(MessageDeliveryKind.HandlerSucceeded, context, context.Envelope));
    }

    // 0 stands for no attempt.
    private static int? ToAttempt(int? attempt)
        => attempt == 0 ? null : attempt;

    private static Consumer? GetConsumer(IFeatureCollection? features)
    {
        var consumers = features?.Get<ReceiveConsumerFeature>();
        return consumers?.CurrentConsumer ?? consumers?.FailedConsumer;
    }

    private static Consumer? GetSender(IExecutionContext? context)
    {
        // Only a bus call sets the message. A forward or a relay has only the envelope.
        if (context is not IDispatchContext { Message: not null })
        {
            return null;
        }

        try
        {
            var accessor = context.Services.GetService<ConsumeContextAccessor>();
            return GetConsumer(accessor?.Context?.Features);
        }
        catch (ObjectDisposedException)
        {
            // The caller disposed its scope while the send ran. Observing must not fail the send.
            return null;
        }
    }

    private static ParkedDeliveryKind GetStoredKind(MessageEnvelope? envelope)
        => RedeliveryExecutor.IsRedelivery(envelope)
            ? ParkedDeliveryKind.Redelivery
            : ParkedDeliveryKind.Scheduled;

    [LoggerMessage(LogLevel.Warning, "An observer failed while reporting {Kind}")]
    private static partial void LogObserverFailed(
        ILogger logger,
        Exception exception,
        MessageDeliveryKind kind);
}

/// <summary>
/// Reports provider-specific delivery decisions to diagnostic event listeners.
/// </summary>
public static class MessageDeliveryExtensions
{
    /// <summary>
    /// Reports a delivery event to registered <see cref="IMessageDeliveryObserver"/> listeners.
    /// Calls are synchronous and do nothing when no listener has opted in.
    /// </summary>
    public static void ReportDelivery(this IMessagingRuntime runtime, in MessageDeliveryEvent delivery)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        runtime.GetDeliveryObservers()?.Report(delivery);
    }

    internal static MessageDeliveryObservers? GetDeliveryObservers(this IMessagingRuntime runtime)
        => runtime is MessagingRuntime messaging
            ? messaging.DeliveryObservers
            : runtime?.Services?.GetService<MessageDeliveryObservers>();

    internal static void ReportDelivery(
        this IExecutionContext context,
        MessageDeliveryKind kind,
        Exception? error = null,
        string? token = null,
        TimeSpan? delay = null,
        ParkedDeliveryKind? parked = null,
        DateTimeOffset? dueTime = null,
        Guid? transactionId = null)
    {
        context.Runtime.GetDeliveryObservers()?.Report(
            new MessageDeliveryEvent(
                kind,
                context,
                context is IDispatchContext dispatch ? dispatch.Envelope : (context as IMessageContext)?.Envelope,
                error,
                token,
                transactionId,
                delay)
            {
                Parked = parked,
                DueTime = dueTime
            });
    }
}
