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
                MessageId = context.MessageId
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
            // A send is opened and closed by different events of one dispatch context.
            Work = delivery.Kind is MessageDeliveryKind.TransportSending
                or MessageDeliveryKind.TransportSent
                or MessageDeliveryKind.TransportFailed
                or MessageDeliveryKind.ScheduleReleased
                    ? context
                    : null,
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
            Host = delivery.Host,
            Consumer = delivery.Consumer,
            Sender = delivery.Sender,
            Attempt = delivery.Attempt
        });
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
