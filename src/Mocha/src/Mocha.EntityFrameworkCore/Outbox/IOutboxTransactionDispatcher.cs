using Microsoft.EntityFrameworkCore;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Sends the outbox messages that one committed transaction wrote.
/// </summary>
internal interface IOutboxTransactionDispatcher
{
    /// <summary>
    /// Sends the pending outbox messages of the transaction in the order they were written. Returns
    /// <c>true</c> when nothing is left to send and <c>false</c> when a send failed or the call was cancelled.
    /// </summary>
    /// <param name="context">The context that wrote the messages.</param>
    /// <param name="transactionId">The identifier of the committed transaction.</param>
    /// <param name="cancellationToken">A token to observe for cancellation.</param>
    ValueTask<bool> DispatchAsync(DbContext context, Guid transactionId, CancellationToken cancellationToken);
}
