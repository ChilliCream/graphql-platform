using Mocha.Middlewares;
using Mocha.Sagas;

namespace Mocha.Testing;

/// <summary>One observation copied before the runtime returns the context to its pool.</summary>
public sealed record TrackedMessage
{
    /// <summary>Order in which the tracker observed this event across participating hosts.</summary>
    public long Sequence { get; internal init; }
    public TimeSpan Timestamp { get; internal init; }
    public TimeSpan? Duration { get; internal init; }
    public required string Host { get; init; }
    public required string Bus { get; init; }
    public required MessageStage Stage { get; init; }
    /// <summary>The pipeline stage that opened this attempt, also available on failure.</summary>
    public MessageStage? StartedAt { get; init; }
    public MessageDeliveryKind? Delivery { get; init; }
    public string? Kind { get; init; }
    public string? Endpoint { get; init; }
    public string? Destination { get; init; }
    public Type? ConsumerType { get; init; }
    public string? ConsumerName { get; init; }
    public Type? MessageType { get; init; }
    public string? MessageIdentity { get; init; }

    /// <summary>The original payload by reference, if it was available without parsing.</summary>
    public object? Message { get; init; }

    /// <summary>An owned copy of a delivery envelope, when supplied by the provider.</summary>
    public MessageEnvelope? Envelope { get; init; }
    public IReadOnlyHeaders? Headers { get; init; }
    public string? MessageId { get; init; }
    public string? CorrelationId { get; init; }
    public string? ConversationId { get; init; }
    public string? CausationId { get; init; }
    public string? BatchId { get; init; }
    public Guid? TransactionId { get; init; }
    public string? Token { get; init; }
    public DateTimeOffset? ScheduledTime { get; init; }
    public TimeSpan? Delay { get; init; }
    public long? AttemptId { get; init; }
    public int ImmediateRetries { get; init; }
    public int DelayedRetries { get; init; }
    public SagaExecutionResult? Saga { get; init; }
    public Exception? Error { get; init; }

    internal object? Origin { get; init; }
    internal bool ReportsDeliveries { get; init; }
    internal string? QueueAddress { get; init; }
    internal bool Forward { get; init; }
}

/// <summary>A pipeline observation. The delivery stage carries a provider-specific decision.</summary>
public enum MessageStage
{
    DispatchStarted,
    Dispatched,
    ReceiveStarted,
    Received,
    ConsumeStarted,
    Consumed,
    ShortCircuited,
    Failed,
    Delivery
}
