using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;

namespace Mocha.Outbox;

/// <summary>
/// Represents a message stored in the Postgres outbox table, awaiting dispatch by the outbox processor.
/// </summary>
/// <param name="id">The unique identifier for this outbox message.</param>
/// <param name="envelope">The serialized message envelope containing headers, body, and routing information.</param>
/// <param name="createdAt">The UTC timestamp when this outbox message was created.</param>
public sealed class OutboxMessage(Guid id, JsonDocument envelope, DateTime createdAt)
{
    /// <summary>
    /// Gets the unique identifier for this outbox message.
    /// </summary>
    public Guid Id { get; private set; } = id;

    /// <summary>
    /// Gets the serialized message envelope containing headers, body, and routing information.
    /// </summary>
    public JsonDocument Envelope { get; private set; } = envelope;

    /// <summary>
    /// Gets the number of times the outbox processor has attempted to dispatch this message.
    /// </summary>
    public int TimesSent { get; private set; }

    /// <summary>
    /// Gets the UTC timestamp when this outbox message was created.
    /// </summary>
    public DateTime CreatedAt { get; private set; } = createdAt;

    /// <summary>
    /// Gets the identifier of the transaction that wrote the message. Messages with the same identifier are
    /// dispatched in the order they were written. <c>null</c> means the message is dispatched on its own.
    /// </summary>
    public Guid? TransactionId { get; internal set; }

    /// <summary>
    /// Gets the ordering key of the message. Messages with the same key are dispatched one at a time in the
    /// order of their <see cref="SequenceNumber"/>, also across transactions. <c>null</c> means the message is
    /// only ordered within its transaction.
    /// </summary>
    public string? OrderingKey { get; internal set; }

    /// <summary>
    /// Gets the number that the database assigns when the message is inserted. Later inserts get higher numbers.
    /// </summary>
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long SequenceNumber { get; private set; }
}
