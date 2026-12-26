namespace Mocha.Transport.Kafka;

/// <summary>
/// Names of the record headers that carry envelope properties. Their values are UTF-8 text.
/// </summary>
internal static class KafkaMessageHeaders
{
    public static readonly ContextDataKey<string> MessageId = new("x-message-id");

    public static readonly ContextDataKey<string> CorrelationId = new("x-correlation-id");

    public static readonly ContextDataKey<string> ResponseAddress = new("x-response-address");

    public static readonly ContextDataKey<string> ContentType = new("x-content-type");

    /// <summary>
    /// The time the message was sent, as Unix milliseconds.
    /// </summary>
    public static readonly ContextDataKey<long> SentAt = new("x-sent-at");

    /// <summary>
    /// The time by which the message must be delivered, as Unix milliseconds.
    /// </summary>
    public static readonly ContextDataKey<long> DeliverBy = new("x-deliver-by");
}
