using Mocha.Middlewares;

namespace Mocha.Outbox;

public sealed class PersistedOutboxMessage(
    Guid id,
    MessageEnvelope envelope,
    int timesSent,
    Guid? transactionId)
{
    public Guid Id { get; } = id;

    public MessageEnvelope Envelope { get; } = envelope;

    public int TimesSent { get; } = timesSent;

    public Guid? TransactionId { get; } = transactionId;
}
