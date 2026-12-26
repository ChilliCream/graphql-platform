using System.Collections.Immutable;

namespace Mocha;

/// <summary>
/// Defines the well-known message header keys used for distributed tracing, message classification, and fault information.
/// </summary>
internal static class MessageHeaders
{
    /// <summary>
    /// Defines the transport-level header names shared by broker integrations.
    /// </summary>
    public static class Transport
    {
        public static readonly ContextDataKey<string> ConversationId = new("x-conversation-id");

        public static readonly ContextDataKey<string> CausationId = new("x-causation-id");

        public static readonly ContextDataKey<string> SourceAddress = new("x-source-address");

        public static readonly ContextDataKey<string> DestinationAddress = new("x-destination-address");

        public static readonly ContextDataKey<string> FaultAddress = new("x-fault-address");

        public static readonly ContextDataKey<string> MessageType = new("x-message-type");

        public static readonly ContextDataKey<ImmutableArray<string>> EnclosedMessageTypes = new(
            "x-enclosed-message-types");

        public static bool IsDefined(string key)
            => key == ConversationId.Key
                || key == CausationId.Key
                || key == SourceAddress.Key
                || key == DestinationAddress.Key
                || key == FaultAddress.Key
                || key == MessageType.Key
                || key == EnclosedMessageTypes.Key;
    }

    /// <summary>
    /// The W3C Trace Context <c>traceparent</c> header (version-traceId-spanId-traceFlags).
    /// </summary>
    public static readonly ContextDataKey<string?> Traceparent = new("traceparent");

    /// <summary>
    /// The W3C Trace Context <c>tracestate</c> header carrying vendor-specific trace data.
    /// </summary>
    public static readonly ContextDataKey<string?> Tracestate = new("tracestate");

    /// <summary>
    /// Indicates the kind of message <see cref="MessageKind"/> it is.
    /// </summary>
    public static readonly ContextDataKey<string?> MessageKind = new("message-kind");

    /// <summary>
    /// The key by which an outbox orders messages of different transactions.
    /// </summary>
    public static readonly ContextDataKey<string?> OrderingKey = new("x-ordering-key");

    /// <summary>
    /// The key that a log based transport, such as Kafka, uses to choose the partition of a message.
    /// </summary>
    public static readonly ContextDataKey<string> PartitionKey = new("partition-key");

    /// <summary>
    /// Defines header keys used by the retry infrastructure.
    /// </summary>
    public static class Retry
    {
        /// <summary>
        /// The header key for tracking the number of delayed redelivery attempts.
        /// </summary>
        public static readonly ContextDataKey<int> DelayedRetryCount = new("delayed-retry-count");
    }

    /// <summary>
    /// Defines header keys for fault information attached to messages that failed processing.
    /// </summary>
    public static class Fault
    {
        /// <summary>
        /// The fully qualified type name of the exception that caused the fault.
        /// </summary>
        public static readonly ContextDataKey<string?> ExceptionType = new("fault-exception-type");

        /// <summary>
        /// The exception message describing the fault.
        /// </summary>
        public static readonly ContextDataKey<string?> Message = new("fault-message");

        /// <summary>
        /// The stack trace of the exception that caused the fault.
        /// </summary>
        public static readonly ContextDataKey<string?> StackTrace = new("fault-stack-trace");

        /// <summary>
        /// The timestamp when the fault occurred.
        /// </summary>
        public static readonly ContextDataKey<string?> Timestamp = new("fault-timestamp");

        /// <summary>
        /// The stream of the dead-lettered record.
        /// </summary>
        internal static ContextDataKey<string> Stream { get; } = new("fault-stream");

        /// <summary>
        /// The group that dead-lettered the record.
        /// </summary>
        internal static ContextDataKey<string> Group { get; } = new("fault-group");

        /// <summary>
        /// The partition of the dead-lettered record.
        /// </summary>
        internal static ContextDataKey<string> Partition { get; } = new("fault-partition");

        /// <summary>
        /// The offset of the dead-lettered record.
        /// </summary>
        internal static ContextDataKey<string> Offset { get; } = new("fault-offset");
    }
}
