namespace Mocha.Outbox;

/// <summary>
/// Extracts the outbox ordering key from a message instance, stored as a feature on <see cref="MessageType"/>.
/// </summary>
internal sealed class OutboxOrderingKeyExtractor(Func<object, string?> extractor)
{
    /// <summary>
    /// Extracts the ordering key from the specified message.
    /// </summary>
    /// <param name="message">The message to extract the ordering key from.</param>
    /// <returns>The ordering key, or <c>null</c> when the message is not ordered.</returns>
    public string? Extract(object message) => extractor(message);

    public static OutboxOrderingKeyExtractor Create<TMessage>(Func<TMessage, string?> extractor)
        => new(message => extractor((TMessage)message));
}
