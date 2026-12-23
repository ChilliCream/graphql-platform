using Microsoft.EntityFrameworkCore;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Sends the outbox messages that one committed transaction wrote.
/// </summary>
internal interface IOutboxTransactionDispatcher
{
    /// <summary>
    /// Sends the pending outbox messages of the transaction in the order they were written, up to the first
    /// message that waits for a message of another transaction with the same ordering key. Returns <c>false</c>
    /// when the outbox processor has to look for messages, because a message is left to send or because a
    /// message with an ordering key was sent, and <c>true</c> otherwise.
    /// </summary>
    /// <param name="context">The context that wrote the messages.</param>
    /// <param name="transactionId">The identifier of the committed transaction.</param>
    /// <param name="cancellationToken">A token to observe for cancellation.</param>
    ValueTask<bool> DispatchAsync(DbContext context, Guid transactionId, CancellationToken cancellationToken);
}
