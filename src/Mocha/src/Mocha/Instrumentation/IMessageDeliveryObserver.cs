using Mocha.Middlewares;

namespace Mocha;

/// <summary>
/// An optional capability of a diagnostic event listener that observes delivery decisions.
/// </summary>
public interface IMessageDeliveryObserver
{
    /// <summary>
    /// Observes a delivery event. Context and envelope data are valid only during the callback.
    /// </summary>
    void OnDelivery(in MessageDeliveryEvent delivery);
}

/// <summary>
/// A delivery decision with the available execution context, envelope and provider metadata.
/// Transaction and cancellation notifications can arrive without an active execution context.
/// </summary>
public readonly record struct MessageDeliveryEvent(
    MessageDeliveryKind Kind,
    IExecutionContext? Context = null,
    MessageEnvelope? Envelope = null,
    Exception? Exception = null,
    string? Token = null,
    Guid? TransactionId = null,
    TimeSpan? Delay = null,
    Uri? Address = null)
{
    /// <summary>
    /// The host information of the bus that reports the event.
    /// </summary>
    public IHostInfo? Host { get; init; }

    /// <summary>
    /// The consumer that runs or that failed, or <c>null</c> when the event has no such consumer.
    /// </summary>
    public Consumer? Consumer { get; init; }

    /// <summary>
    /// The number of the consumer attempt, counted from 1 across retries and redeliveries, or
    /// <c>null</c> when no attempt has run in the context of the event.
    /// </summary>
    public int? Attempt { get; init; }
}

/// <summary>
/// The delivery stage or decision observed by the messaging runtime.
/// </summary>
public enum MessageDeliveryKind
{
    /// <summary>The transport is about to send an envelope.</summary>
    TransportSending,

    /// <summary>The transport send returned successfully.</summary>
    TransportSent,

    /// <summary>The transport send threw an exception.</summary>
    TransportFailed,

    Enqueued,

    ReceiverStarted,

    ReceiverStopped,

    /// <summary>The transport's acknowledgement or completion call returned successfully.</summary>
    Acknowledged,

    /// <summary>The transport's release or requeue call returned successfully.</summary>
    Released,

    /// <summary>The endpoint could no longer settle the delivery.</summary>
    SettlementSkipped,

    /// <summary>The endpoint encountered an error settling the delivery.</summary>
    SettlementFailed,

    /// <summary>An outbox accepted an envelope for persistence.</summary>
    OutboxStaged,

    /// <summary>The provider observed the outbox transaction commit.</summary>
    OutboxCommitted,

    /// <summary>The provider observed the outbox transaction roll back.</summary>
    OutboxRolledBack,

    OutboxOutcomeUnknown,

    /// <summary>The scheduling store accepted the envelope.</summary>
    Scheduled,

    /// <summary>The store confirmed cancellation of a scheduled message.</summary>
    ScheduleCancelled,

    /// <summary>A scheduling worker released the envelope for transport.</summary>
    ScheduleReleased,

    /// <summary>The inbox recognized an earlier delivery to this consumer.</summary>
    InboxDuplicate,

    /// <summary>The consumer bypassed inbox deduplication.</summary>
    InboxSkipped,

    /// <summary>The terminal consumer is about to run.</summary>
    HandlerStarted,

    /// <summary>The terminal consumer returned successfully.</summary>
    HandlerSucceeded,

    /// <summary>The terminal consumer threw an exception.</summary>
    HandlerFailed,

    /// <summary>The consumer will retry within this delivery.</summary>
    Retrying,

    /// <summary>The consumer exhausted its immediate retries.</summary>
    RetriesExhausted,

    /// <summary>The receive pipeline arranged another delivery.</summary>
    Redelivered,

    /// <summary>The receive pipeline exhausted delayed redelivery attempts.</summary>
    RedeliveriesExhausted,

    /// <summary>The pipeline discarded this message without forwarding it.</summary>
    Discarded,

    /// <summary>The delivery deadline passed before processing.</summary>
    Expired,

    /// <summary>The receive pipeline forwarded an unhandled message.</summary>
    Skipped,

    /// <summary>The receive pipeline forwarded a failed message to the error endpoint.</summary>
    DeadLettered,

    /// <summary>The receive pipeline replied with a fault.</summary>
    Faulted,

    /// <summary>One attempt of a consumer starts.</summary>
    AttemptStarted,

    /// <summary>The consumer and every consumer middleware inside the retry returned.</summary>
    AttemptSucceeded,

    /// <summary>The consumer or a consumer middleware around it threw an exception.</summary>
    AttemptFailed
}
