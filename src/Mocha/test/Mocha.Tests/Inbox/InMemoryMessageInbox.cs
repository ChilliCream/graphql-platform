using System.Collections.Concurrent;
using Mocha.Inbox;
using Mocha.Middlewares;

namespace Mocha.Tests.Inbox;

internal sealed class InMemoryMessageInbox : IMessageInbox
{
    private readonly ConcurrentDictionary<(string MessageId, string ConsumerType), MessageEnvelope> _processed = new();

    private int _failures;

    public ConcurrentBag<MessageEnvelope> RecordedEnvelopes { get; } = [];

    public bool TransactionalClaims { get; init; } = true;

    /// <summary>
    /// The ID of a message whose existence check and claim throw.
    /// </summary>
    public string? FailingMessageId { get; init; }

    /// <summary>
    /// How often the check or claim of <see cref="FailingMessageId"/> throws.
    /// </summary>
    public int FailureCount { get; init; } = int.MaxValue;

    public ValueTask<bool> IsClaimTransactionalAsync(CancellationToken cancellationToken)
        => new(TransactionalClaims);

    public ValueTask<bool> ExistsAsync(
        string messageId,
        string consumerType,
        CancellationToken cancellationToken)
    {
        ThrowIfFailing(messageId);

        return ValueTask.FromResult(_processed.ContainsKey((messageId, consumerType)));
    }

    public ValueTask<bool> TryClaimAsync(
        MessageEnvelope envelope,
        string consumerType,
        CancellationToken cancellationToken)
    {
        if (envelope.MessageId is null)
        {
            return ValueTask.FromResult(false);
        }

        ThrowIfFailing(envelope.MessageId);

        var claimed = _processed.TryAdd((envelope.MessageId, consumerType), envelope);
        if (claimed)
        {
            RecordedEnvelopes.Add(envelope);
        }

        return ValueTask.FromResult(claimed);
    }

    public ValueTask RecordAsync(
        MessageEnvelope envelope,
        string consumerType,
        CancellationToken cancellationToken)
    {
        if (envelope.MessageId is not null)
        {
            _processed.TryAdd((envelope.MessageId, consumerType), envelope);
        }

        RecordedEnvelopes.Add(envelope);
        return ValueTask.CompletedTask;
    }

    public ValueTask<int> CleanupAsync(
        TimeSpan maxAge,
        CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(0);
    }

    private void ThrowIfFailing(string messageId)
    {
        if (messageId == FailingMessageId && Interlocked.Increment(ref _failures) <= FailureCount)
        {
            throw new InvalidOperationException("The inbox failed.");
        }
    }
}
