using Mocha.Middlewares;
using Mocha.Sagas;

namespace Mocha;

/// <summary>
/// An optional capability of a diagnostic event listener that observes delivery decisions.
/// </summary>
public interface IMessageDeliveryObserver
{
    /// <summary>
    /// Observes a delivery event. Context and envelope data are valid only during the callback.
    /// An event about a batch is observed once for each message of the batch.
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
    /// The id of the outbox row the event is about. Null when the event is not about an outbox row.
    /// </summary>
    public Guid? OutboxRowId { get; init; }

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

    /// <summary>
    /// The id of a copy of a message in a queue, the same from its enqueue to its settlement, or <c>null</c>
    /// when there is none; <see cref="Broker"/>, <see cref="Address"/> and the id together name the copy.
    /// On <see cref="MessageDeliveryKind.TransportSent"/> it is the id that the copies of the send share.
    /// </summary>
    public string? DeliveryId { get; init; }

    /// <summary>
    /// <c>true</c> when the delivery came without an id, so <see cref="DeliveryId"/> was created on receive
    /// and no <see cref="MessageDeliveryKind.Enqueued"/> report has it.
    /// </summary>
    public bool IsDeliveryIdCreatedOnReceive { get; init; }

    /// <summary>
    /// <c>true</c> on <see cref="MessageDeliveryKind.TransportFailed"/> when the broker may have delivered the
    /// message although the send failed; only the RabbitMQ transport tells.
    /// </summary>
    public bool MayBeDelivered { get; init; }

    /// <summary>
    /// The broker that holds the queue at <see cref="Address"/> or that took the send, or <c>null</c> when
    /// none is reported. Two hosts that report the same broker and address mean the same queue.
    /// </summary>
    public string? Broker { get; init; }

    /// <summary>
    /// The consumer in whose context the application called the bus, or <c>null</c> when the call
    /// was made outside a handler or the event does not come from a bus call.
    /// </summary>
    public Consumer? Sender { get; init; }

    /// <summary>
    /// Why the message waits, or <c>null</c> when the event does not report a waiting message.
    /// </summary>
    public ParkedDeliveryKind? Parked { get; init; }

    /// <summary>
    /// When the waiting message is due, by the <see cref="TimeProvider"/> of the host, or
    /// <c>null</c> when the event does not report a waiting message.
    /// </summary>
    public DateTimeOffset? DueTime { get; init; }

    /// <summary>
    /// The saga step, or <c>null</c> when the event does not report one.
    /// </summary>
    public SagaStep? SagaStep { get; init; }
}

/// <summary>
/// The reason why a message waits.
/// </summary>
public enum ParkedDeliveryKind
{
    /// <summary>A consumer waits to retry the message within the same delivery.</summary>
    Retry,

    /// <summary>The message is stored until it is delivered again.</summary>
    Redelivery,

    /// <summary>The message is stored until the time it was scheduled for.</summary>
    Scheduled,

    /// <summary>The message waits at an open circuit breaker within the same delivery.</summary>
    CircuitBreaker,

    /// <summary>The message stays in the outbox until the relay tries to send it again.</summary>
    OutboxRelay,

    /// <summary>
    /// The message waits within the same delivery until its batch is full or the batch timeout
    /// has passed.
    /// </summary>
    Batch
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
    /// <remarks>
    /// A context that lives on after its external transaction was committed reports no outcome
    /// until it lets go of that transaction. A row is still reported as committed when a savepoint
    /// rollback that EF Core does not see discards it, on the <c>DbTransaction</c> of the
    /// application or with SQL inside a <c>TransactionScope</c>.
    /// </remarks>
    OutboxCommitted,

    /// <summary>The provider observed the outbox transaction roll back.</summary>
    OutboxRolledBack,

    /// <summary>The provider cannot tell whether the outbox transaction committed.</summary>
    /// <remarks>
    /// The event has no exception when an external transaction is still open as its context lets go
    /// of it, and no later event reports how that transaction ended. In every other case the
    /// exception says why the outcome is unknown.
    /// </remarks>
    OutboxOutcomeUnknown,

    /// <summary>The scheduling store accepted the envelope.</summary>
    /// <remarks>
    /// With a <see cref="MessageDeliveryEvent.TransactionId"/> the message is not stored yet, and
    /// <see cref="ScheduleCommitted"/>, <see cref="ScheduleRolledBack"/> or
    /// <see cref="ScheduleOutcomeUnknown"/> follows for the token.
    /// </remarks>
    Scheduled,

    /// <summary>The store confirmed cancellation of a scheduled message.</summary>
    /// <remarks>
    /// With a <see cref="MessageDeliveryEvent.TransactionId"/> the message is not cancelled yet, and
    /// <see cref="ScheduleCommitted"/>, <see cref="ScheduleRolledBack"/> or
    /// <see cref="ScheduleOutcomeUnknown"/> follows for the token.
    /// </remarks>
    ScheduleCancelled,

    /// <summary>A scheduling worker released the envelope for transport.</summary>
    ScheduleReleased,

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

    /// <summary>
    /// The receive pipeline forwarded a message that nothing consumed, which also covers a failed
    /// message whose dead-lettering failed.
    /// </summary>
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
    AttemptFailed,

    /// <summary>
    /// The outbox relay needs no further work for a row: it was sent, handed to the scheduling
    /// store, or had expired.
    /// </summary>
    /// <remarks>
    /// The relay reports this before it deletes the row and commits, so a row whose commit fails is
    /// sent again and reports <see cref="TransportSending"/> again. The event can arrive before
    /// <see cref="OutboxCommitted"/>.
    /// </remarks>
    OutboxRelayed,

    /// <summary>
    /// The outbox relay could not complete a row, which stays in the outbox and is tried again
    /// after <see cref="MessageDeliveryEvent.Delay"/>.
    /// </summary>
    OutboxRelayFailed,

    /// <summary>
    /// A saga saved or removed the state of an instance. It is reported before the messages that
    /// the saga publishes, sends or replies with after the step.
    /// </summary>
    SagaTransitioned,

    /// <summary>
    /// A message waits at an open circuit breaker before it is tried again. It is reported for
    /// every wait.
    /// </summary>
    CircuitOpen,

    /// <summary>
    /// A saga step failed because another writer changed the saga state, and it runs again at once.
    /// It takes the place of <see cref="AttemptFailed"/>, and the next
    /// <see cref="AttemptStarted"/> has the same attempt number.
    /// </summary>
    SagaConflict,

    /// <summary>
    /// A delivery reached the end of the receive pipeline and no consumer matched its message.
    /// </summary>
    NoConsumerMatched,

    /// <summary>
    /// The transaction in which a scheduled message was stored or cancelled was committed. A token
    /// that was stored and cancelled in one transaction has no message left and is not committed.
    /// </summary>
    ScheduleCommitted,

    /// <summary>
    /// A transaction left a scheduled message as it was before: it was not stored, or its
    /// cancellation did not take effect.
    /// </summary>
    ScheduleRolledBack,

    /// <summary>
    /// The provider cannot tell whether a transaction stored or cancelled a scheduled message.
    /// </summary>
    ScheduleOutcomeUnknown,

    /// <summary>
    /// A scheduling worker has nothing more to do for a token: the message was sent, or given up.
    /// </summary>
    /// <remarks>The event can arrive before <see cref="ScheduleCommitted"/>.</remarks>
    ScheduleRelayed,

    /// <summary>
    /// A scheduling worker could not send a message, which stays stored and is tried again after
    /// <see cref="MessageDeliveryEvent.Delay"/>.
    /// </summary>
    ScheduleRelayFailed,

    /// <summary>
    /// A message waits in a batch that is still collecting. The batch runs when it is full, and at
    /// <see cref="MessageDeliveryEvent.DueTime"/> at the latest.
    /// </summary>
    BatchWaiting,

    /// <summary>
    /// The last delivery that the transport allows failed and the message stays in its queue, from
    /// which it is not delivered again.
    /// </summary>
    DeliveryLimitReached
}
