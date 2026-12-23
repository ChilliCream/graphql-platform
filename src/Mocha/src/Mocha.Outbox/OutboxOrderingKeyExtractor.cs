namespace Mocha.Outbox;

/// <summary>
/// Extracts the outbox ordering key from a message instance, stored as a feature on <see cref="MessageType"/>.
/// </summary>
internal abstract class OutboxOrderingKeyExtractor
{
    /// <summary>
    /// Extracts the ordering key from the specified message.
    /// </summary>
    /// <param name="message">The message to extract the ordering key from.</param>
    /// <returns>The ordering key, or <c>null</c> when the message is not ordered.</returns>
    public abstract string? Extract(object message);
}

/// <summary>
/// Extracts the outbox ordering key from a message of type <typeparamref name="TMessage"/>.
/// </summary>
internal sealed class OutboxOrderingKeyExtractor<TMessage>(Func<TMessage, string?> extractor)
    : OutboxOrderingKeyExtractor
{
    /// <inheritdoc />
    public override string? Extract(object message) => extractor((TMessage)message);
}
