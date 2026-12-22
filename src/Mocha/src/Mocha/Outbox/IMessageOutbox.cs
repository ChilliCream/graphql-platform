using Mocha.Middlewares;

namespace Mocha.Outbox;

/// <summary>
/// Defines the contract for persisting outgoing message envelopes to a durable outbox store.
/// </summary>
/// <remarks>
/// Implementations are responsible for transactionally storing envelopes so they can be
/// relayed to the transport at a later time, providing at-least-once delivery guarantees.
/// </remarks>
public interface IMessageOutbox
{
    /// <summary>
    /// Persists the specified message envelope to the outbox store.
    /// </summary>
    /// <param name="envelope">The message envelope to persist, containing headers and payload.</param>
    /// <param name="cancellationToken">A token to cancel the persistence operation.</param>
    /// <returns>A value task that completes when the envelope has been durably stored.</returns>
    ValueTask PersistAsync(MessageEnvelope envelope, CancellationToken cancellationToken);

    /// <summary>
    /// Persists the specified message envelope to the outbox store. Envelopes with the same ordering key are
    /// relayed one at a time in the order they were persisted, also across transactions.
    /// </summary>
    /// <param name="envelope">The message envelope to persist, containing headers and payload.</param>
    /// <param name="orderingKey">
    /// The ordering key of the message. <c>null</c> means the message is only ordered within its transaction.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the persistence operation.</param>
    /// <returns>A value task that completes when the envelope has been durably stored.</returns>
    /// <exception cref="NotSupportedException">
    /// The outbox does not support ordering keys and <paramref name="orderingKey"/> is not <c>null</c>.
    /// </exception>
    ValueTask PersistAsync(MessageEnvelope envelope, string? orderingKey, CancellationToken cancellationToken)
        => orderingKey is null
            ? PersistAsync(envelope, cancellationToken)
            : throw ThrowHelper.OutboxOrderingKeyNotSupported(GetType());
}
