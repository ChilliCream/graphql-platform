using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// Copies what the bus reports into the recorder. The recorder holds all state.
/// </summary>
internal sealed class HarnessListener(HarnessRecorder recorder)
    : MessagingDiagnosticEventListener, IMessageDeliveryObserver
{
    public override IDisposable Dispatch(IDispatchContext context)
        => Open(
            new HarnessEvent
            {
                Stage = HarnessStage.DispatchStarted,
                Work = new object(),
                Call = context,
                // A forward to another queue gets a new id, but sends the message of the envelope.
                MessageId = context.Envelope?.MessageId ?? context.MessageId,
                Origin = OriginOf(context),
                Sender = SenderOf(context),
                Requester = context.Headers.GetMessageKind() == MessageKind.Request
                    ? RequesterOf(context)
                    : null
            },
            HarnessStage.DispatchEnded);

    public override IDisposable Receive(IReceiveContext context)
        => Open(
            new HarnessEvent
            {
                Stage = HarnessStage.ReceiveStarted,
                Work = new object(),
                MessageId = context.MessageId,
                Envelope = Copy(context.Envelope),
                Source = SourceOf(context),
                DeliveryId = context.Features.Get<ReceiveDeliveryFeature>()?.DeliveryId
            },
            HarnessStage.ReceiveEnded);

    public void OnDelivery(in MessageDeliveryEvent delivery)
    {
        var context = delivery.Context;

        recorder.Record(new HarnessEvent
        {
            Stage = HarnessStage.Delivery,
            Delivery = delivery.Kind,
            // The events of one send and of one attempt share their context.
            Work = delivery.Kind is MessageDeliveryKind.TransportSending
                or MessageDeliveryKind.TransportSent
                or MessageDeliveryKind.TransportFailed
                or MessageDeliveryKind.ScheduleReleased
                or MessageDeliveryKind.HandlerSucceeded
                or MessageDeliveryKind.HandlerFailed
                or MessageDeliveryKind.AttemptSucceeded
                or MessageDeliveryKind.AttemptFailed
                or MessageDeliveryKind.SagaTransitioned
                or MessageDeliveryKind.SagaConflict
                    ? context
                    : null,
            Message = delivery.Kind is MessageDeliveryKind.AttemptSucceeded
                or MessageDeliveryKind.AttemptFailed
                or MessageDeliveryKind.DeadLettered
                or MessageDeliveryKind.NoConsumerMatched
                && context is not null
                    ? MessageOf(context, delivery.Envelope)
                    : null,
            HasContext = context is not null,
            Call = context as IDispatchContext,
            MessageId = delivery.Envelope?.MessageId
                ?? (context as IMessageContext)?.MessageId
                ?? (context as IDispatchContext)?.MessageId,
            Envelope = Copy(delivery.Envelope),
            Broker = delivery.Broker,
            Address = delivery.Address?.ToString(),
            Source = context is IReceiveContext receive ? SourceOf(receive) : null,
            DeliveryId = delivery.DeliveryId,
            Token = delivery.Token,
            Parked = delivery.Parked,
            DueTime = delivery.DueTime,
            Delay = delivery.Delay,
            Exception = delivery.Exception,
            TransactionId = delivery.TransactionId,
            OutboxRowId = delivery.OutboxRowId,
            Host = delivery.Host,
            Consumer = delivery.Consumer,
            Endpoint = (context as IMessageContext)?.Endpoint,
            Sender = delivery.Sender,
            Attempt = delivery.Attempt,
            Origin = context is IDispatchContext dispatch ? OriginOf(dispatch) : null,
            // The state can be copied only while the step is being reported.
            Transition = delivery.SagaStep is { } step && step.From != step.To
                ? new RecordedTransition(
                    (step.SagaName, step.SagaId),
                    step.From,
                    step.To,
                    step.CopyState(),
                    step.IsCommitted)
                : null
        });
    }

    // The handler deserializes the message. An attempt can end before that, and the envelope is
    // read then.
    private static object? MessageOf(IExecutionContext context, MessageEnvelope? envelope)
        => context.Features.Get<MessageParsingFeature>()?.Message
            ?? (envelope is null ? null : EnvelopeReader.Read(context.Runtime, envelope));

    // Only a bus call sets the message. A forward or a relay has only the envelope.
    private static MessageOrigin? OriginOf(IDispatchContext context)
        => context.Message is { } message
            ? new MessageOrigin(
                message,
                KindOf(message, context),
                context.ScheduledTime is not null,
                context.MessageType?.IsInternal is true)
            : null;

    // A request that is sent with a reply address, as a saga sends one, is answered like any other.
    private static string? KindOf(object message, IDispatchContext context)
    {
        var kind = context.Headers.GetMessageKind();

        return kind == MessageKind.Send
            && message is IEventRequest
            && context.ResponseAddress is not null
                ? MessageKind.Request
                : kind;
    }

    private static Consumer? SenderOf(IDispatchContext context)
        => context.Message is null
            ? null
            : HandledBy(context)?.Features.Get<ReceiveConsumerFeature>()?.CurrentConsumer;

    private static (string Source, string DeliveryId, Func<bool> IsAwaited)? RequesterOf(
        IDispatchContext context)
        => HandledBy(context) is IReceiveContext handled
            && SourceOf(handled) is { } source
            && handled.Features.Get<ReceiveDeliveryFeature>()?.DeliveryId is { } id
            && context.CorrelationId is { } correlationId
                ? (source, id, AwaitedBy(
                    context.Runtime.Services.GetRequiredService<DeferredResponseManager>(),
                    correlationId,
                    context.CancellationToken))
                : null;

    /// <summary>
    /// Returns a function that tells whether the sender of the request still waits for its reply.
    /// </summary>
    internal static Func<bool> AwaitedBy(
        DeferredResponseManager responses,
        string correlationId,
        CancellationToken cancellationToken)
        => () =>
        {
            var reply = responses.GetPromise(correlationId);

            // Observes the failure of the request, so that it is not reported as unobserved.
            _ = reply.ContinueWith(static t => t.Exception, TaskScheduler.Default);

            // A cancelled wait can end after the cancellation has returned, and the token shows
            // it by then. A wait that ends during the cancellation leaves the token as it was.
            return !cancellationToken.IsCancellationRequested && !reply.IsCompleted;
        };

    // The context of the message whose handler makes the bus call.
    private static IConsumeContext? HandledBy(IDispatchContext context)
    {
        try
        {
            return context.Services.GetService<ConsumeContextAccessor>()?.Context;
        }
        catch (ObjectDisposedException)
        {
            // The caller disposed its scope while the send ran. Observing must not fail the send.
            return null;
        }
    }

    private Scope Open(HarnessEvent started, HarnessStage ended)
    {
        recorder.Record(started);
        return new Scope(recorder, started with { Stage = ended });
    }

    private static string? SourceOf(IReceiveContext context)
        => context.Endpoint.Source.Address?.ToString();

    private static MessageEnvelope? Copy(MessageEnvelope? envelope)
        => envelope is null ? null : MessageEnvelope.CopyWithOwnedBody(envelope);

    private sealed class Scope(HarnessRecorder recorder, HarnessEvent ended) : IDisposable
    {
        public void Dispose() => recorder.Record(ended);
    }
}
