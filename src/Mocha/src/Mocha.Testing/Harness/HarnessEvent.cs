using Mocha.Middlewares;
using Mocha.Sagas;

namespace Mocha.Testing;

/// <summary>
/// Which of the reports of the bus an event comes from.
/// </summary>
internal enum HarnessStage
{
    Delivery,
    DispatchStarted,
    DispatchEnded,
    ReceiveStarted,
    ReceiveEnded
}

/// <summary>
/// What one event of the bus says, copied while the context and the envelope were valid.
/// </summary>
internal sealed record HarnessEvent
{
    public required HarnessStage Stage { get; init; }

    public MessageDeliveryKind? Delivery { get; init; }

    /// <summary>
    /// Identifies the open scope, the running send or the running attempt that the event is about.
    /// </summary>
    public object? Work { get; init; }

    /// <summary>
    /// Whether the bus reports the event from a context. A transport has none for what it does
    /// to a queue by itself.
    /// </summary>
    public bool HasContext { get; init; }

    /// <summary>
    /// The dispatch context of a bus call, on the events of that call.
    /// </summary>
    public object? Call { get; init; }

    /// <summary>
    /// The received message object, on the end of an attempt, on a dead letter and on a message
    /// that no consumer matched, or null when there is none or it cannot be deserialized.
    /// </summary>
    public object? Message { get; init; }

    public string? MessageId { get; init; }

    public MessageEnvelope? Envelope { get; init; }

    public string? Broker { get; init; }

    public string? Address { get; init; }

    /// <summary>
    /// The address of the queue that the receive endpoint of the event consumes.
    /// </summary>
    public string? Source { get; init; }

    public string? DeliveryId { get; init; }

    /// <summary>
    /// The queue and the delivery of the handler that sends a request, on the start of that
    /// dispatch, or null when no handler sends it. <c>IsAwaited</c> tells whether the handler
    /// still waits for the reply.
    /// </summary>
    public (string Source, string DeliveryId, Func<bool> IsAwaited)? Requester { get; init; }

    public string? Token { get; init; }

    public ParkedDeliveryKind? Parked { get; init; }

    public DateTimeOffset? DueTime { get; init; }

    public TimeSpan? Delay { get; init; }

    public Exception? Exception { get; init; }

    public Guid? TransactionId { get; init; }

    public Guid? OutboxRowId { get; init; }

    public IHostInfo? Host { get; init; }

    public Consumer? Consumer { get; init; }

    /// <summary>
    /// The receive endpoint that accepted the message, on the events of a received message.
    /// </summary>
    public ReceiveEndpoint? Endpoint { get; init; }

    public Consumer? Sender { get; init; }

    public int? Attempt { get; init; }

    /// <summary>
    /// What application code sent, on the events of a bus call only.
    /// </summary>
    public MessageOrigin? Origin { get; init; }

    /// <summary>
    /// The saga step of the event, or null when it reports no step to another state.
    /// </summary>
    public RecordedTransition? Transition { get; init; }

    /// <summary>
    /// Completed once a redelivery has started, on the event of that redelivery.
    /// </summary>
    public TaskCompletionSource? Started { get; init; }
}

/// <summary>
/// What a bus call sends. An internal message is one that the bus defines for its own use.
/// </summary>
internal sealed record MessageOrigin(
    object Message,
    string? Kind,
    bool IsScheduled,
    bool IsInternal);

/// <summary>
/// One saga step to another state, with a copy of the state as saved after it. A step that is not
/// committed is part of a transaction of its attempt.
/// </summary>
internal sealed class RecordedTransition(
    (string SagaName, Guid SagaId) instance,
    string from,
    string to,
    SagaStateBase state,
    bool isCommitted)
{
    public (string SagaName, Guid SagaId) Instance => instance;

    public string From => from;

    public string To => to;

    public SagaStateBase State => state;

    public bool IsCommitted => isCommitted;
}
