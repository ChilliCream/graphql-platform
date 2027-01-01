using System.Collections.Concurrent;
using System.Diagnostics;
using Mocha.Features;
using Mocha.Middlewares;
using Mocha.Sagas;

namespace Mocha.Testing;

internal sealed class TrackingListener(MessageTracker tracker, string host, string bus)
    : MessagingDiagnosticEventListener, IMessageDeliveryObserver
{
    private readonly ConcurrentDictionary<(IExecutionContext, MessageStage), Attempt> _active = new();

    public override IDisposable Dispatch(IDispatchContext context)
        => Begin(context, MessageStage.DispatchStarted);

    public override IDisposable Receive(IReceiveContext context)
        => Begin(context, MessageStage.ReceiveStarted);

    public override IDisposable Consume(IConsumeContext context)
        => Begin(context, MessageStage.ConsumeStarted);

    public override void DispatchError(IDispatchContext context, Exception exception)
        => Fail(context, MessageStage.DispatchStarted, exception);

    public override void ReceiveError(IReceiveContext context, Exception exception)
        => Fail(context, MessageStage.ReceiveStarted, exception);

    public override void ConsumeError(IConsumeContext context, Exception exception)
        => Fail(context, MessageStage.ConsumeStarted, exception);

    public void OnDelivery(in MessageDeliveryEvent delivery)
    {
        if (delivery.Kind is MessageDeliveryKind.AttemptStarted
            or MessageDeliveryKind.AttemptSucceeded
            or MessageDeliveryKind.AttemptFailed
            or MessageDeliveryKind.OutboxRelayed
            or MessageDeliveryKind.OutboxRelayFailed
            or MessageDeliveryKind.SagaTransitioned
            or MessageDeliveryKind.SagaConflict
            or MessageDeliveryKind.CircuitOpen)
        {
            return;
        }

        Attempt? attempt = null;
        if (delivery.Context is { } context)
        {
            if (!_active.TryGetValue((context, MessageStage.ConsumeStarted), out attempt))
            {
                var stage = context is IDispatchContext
                    ? MessageStage.DispatchStarted
                    : MessageStage.ReceiveStarted;
                _active.TryGetValue((context, stage), out attempt);
            }

            if (delivery.Kind == MessageDeliveryKind.HandlerSucceeded && attempt is not null)
            {
                attempt.Handled = true;
            }
        }

        Observe(delivery.Context, MessageStage.Delivery, attempt, delivery);
    }

    private Attempt Begin(IExecutionContext context, MessageStage stage)
    {
        var attempt = new Attempt(this, context, stage, tracker.NextAttemptId());
        _active[(context, stage)] = attempt;
        Observe(context, stage, attempt);
        return attempt;
    }

    private void Fail(IExecutionContext context, MessageStage stage, Exception error)
    {
        if (_active.TryGetValue((context, stage), out var attempt))
        {
            attempt.Error = error;
        }
    }

    private void End(IExecutionContext context, MessageStage start)
    {
        if (_active.TryRemove((context, start), out var attempt))
        {
            var stage = start switch
            {
                _ when attempt.Error is not null => MessageStage.Failed,
                MessageStage.DispatchStarted => MessageStage.Dispatched,
                MessageStage.ReceiveStarted => MessageStage.Received,
                _ when attempt.Handled => MessageStage.Consumed,
                _ => MessageStage.ShortCircuited
            };
            Observe(context, stage, attempt);
        }
    }

    private void Observe(
        IExecutionContext? context,
        MessageStage stage,
        Attempt? attempt,
        MessageDeliveryEvent? delivery = null)
    {
        if (context is IBatchConsumeContext batch)
        {
            for (var i = 0; i < batch.Message.Count; i++)
            {
                Record(context, batch.Message.GetContext(i), stage, attempt, delivery);
            }
        }
        else
        {
            Record(context, context as IMessageContext, stage, attempt, delivery);
        }
    }

    private void Record(
        IExecutionContext? context,
        IMessageContext? incoming,
        MessageStage stage,
        Attempt? attempt,
        MessageDeliveryEvent? delivery)
    {
        var outgoing = context as IDispatchContext;
        var envelope = delivery?.Envelope;
        var wire = envelope ?? outgoing?.Envelope;
        var headers = envelope?.Headers ?? incoming?.Headers ?? outgoing?.Headers;
        var consumer = context?.Features.Get<ReceiveConsumerFeature>()?.CurrentConsumer;
        var retry = context?.Features.Get<RetryFeature>();
        var message = outgoing?.Message ?? incoming?.Features.Get<MessageParsingFeature>()?.Message;
        var type = incoming?.MessageType ?? outgoing?.MessageType;
        var closed = stage is MessageStage.Consumed or MessageStage.Dispatched
            or MessageStage.Received or MessageStage.ShortCircuited or MessageStage.Failed;
        tracker.Record(new TrackedMessage
        {
            Stage = stage,
            StartedAt = attempt?.Stage,
            Host = host,
            Bus = bus,
            AttemptId = attempt?.Id,
            Duration = closed && attempt is not null ? Stopwatch.GetElapsedTime(attempt.Started) : null,
            Endpoint = incoming?.Endpoint?.Name ?? outgoing?.Endpoint?.Name,
            Destination = delivery?.Address?.ToString()
                ?? envelope?.DestinationAddress
                ?? incoming?.DestinationAddress?.ToString()
                ?? outgoing?.DestinationAddress?.ToString(),
            ConsumerType = consumer?.Identity,
            ConsumerName = consumer?.Name,
            Message = message,
            MessageType = message?.GetType() ?? type?.RuntimeType,
            MessageIdentity = envelope?.MessageType ?? type?.Identity ?? incoming?.Envelope?.MessageType,
            MessageId = wire?.MessageId ?? incoming?.MessageId ?? outgoing?.MessageId,
            ConversationId = wire?.ConversationId
                ?? incoming?.ConversationId
                ?? outgoing?.ConversationId,
            CorrelationId = wire?.CorrelationId
                ?? incoming?.CorrelationId
                ?? outgoing?.CorrelationId,
            CausationId = wire?.CausationId ?? incoming?.CausationId ?? outgoing?.CausationId,
            BatchId = (context as IBatchConsumeContext)?.BatchId,
            Kind = headers?.GetMessageKind(),
            Headers = headers is null ? null : new Headers(headers),
            ImmediateRetries = retry?.ImmediateRetryCount ?? 0,
            DelayedRetries = retry?.DelayedRetryCount ?? 0,
            Saga = context?.Features.Get<SagaFeature>()?.Result,
            Delivery = delivery?.Kind,
            Envelope = envelope is null ? null : MessageEnvelope.CopyWithOwnedBody(envelope),
            Token = delivery?.Token,
            Delay = delivery?.Delay,
            ScheduledTime = envelope?.ScheduledTime ?? outgoing?.ScheduledTime,
            TransactionId = delivery?.TransactionId,
            Error = delivery?.Exception ?? attempt?.Error,
            Origin = TestRunContext.Current(tracker),
            ReportsDeliveries = outgoing?.Endpoint?.Transport.ReportsQueueDeliveries ?? false,
            QueueAddress = delivery?.Address?.ToString(),
            Forward = delivery?.Kind == MessageDeliveryKind.TransportSent
                && IsForward(outgoing?.Endpoint)
        });
    }

    private static bool IsForward(DispatchEndpoint? endpoint)
    {
        if (endpoint is null)
        {
            return false;
        }

        foreach (var receiver in endpoint.Transport.ReceiveEndpoints)
        {
            var features = receiver.Features;
            if (ReferenceEquals(features.Get<ReceiveFaultEndpointFeature>()?.Endpoint, endpoint)
                || ReferenceEquals(
                    features.Get<ReceiveSkippedEndpointFeature>()?.Endpoint,
                    endpoint))
            {
                return true;
            }
        }

        return false;
    }

    private sealed class Attempt(
        TrackingListener listener,
        IExecutionContext context,
        MessageStage start,
        long id) : IDisposable
    {
        public MessageStage Stage => start;
        public long Id { get; } = id;
        public long Started { get; } = Stopwatch.GetTimestamp();
        public Exception? Error { get; set; }
        public bool Handled { get; set; }

        public void Dispose() => listener.End(context, start);
    }
}
