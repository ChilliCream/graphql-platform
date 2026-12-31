namespace Mocha.Outbox;

/// <summary>
/// Extension methods for configuring how the outbox sends the messages of a message type.
/// </summary>
public static class OutboxMessageTypeExtensions
{
    /// <summary>
    /// Configures an ordering key extractor for this message type. The outbox sends messages with the same
    /// ordering key one at a time in the order they were written, also when different transactions wrote them.
    /// The key is shared by all message types of the outbox and is sent in the <c>x-ordering-key</c> header.
    /// </summary>
    /// <typeparam name="TMessage">The message type.</typeparam>
    /// <param name="descriptor">The message type descriptor.</param>
    /// <param name="extractor">
    /// A function that extracts the ordering key from a message instance. <c>null</c> means the message is only
    /// ordered within its transaction, unless its headers already contain an ordering key.
    /// </param>
    /// <returns>The descriptor for method chaining.</returns>
    public static IMessageTypeDescriptor UseOutboxOrderingKey<TMessage>(
        this IMessageTypeDescriptor descriptor,
        Func<TMessage, string?> extractor)
    {
        ArgumentNullException.ThrowIfNull(extractor);

        descriptor.Extend().Configuration.Features.Set<OutboxOrderingKeyExtractor>(
            new OutboxOrderingKeyExtractor<TMessage>(extractor));

        return descriptor;
    }
}
