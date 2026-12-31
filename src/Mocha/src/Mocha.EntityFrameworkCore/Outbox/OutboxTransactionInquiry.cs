namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Asks the database once what became of one of its transactions, and keeps the answer.
/// </summary>
/// <param name="transactionId">
/// The id that the database gives the transaction, or <c>null</c> when it was not read.
/// </param>
/// <param name="ask">
/// Returns the outcome without throwing. An unknown outcome has no failure when the transaction is
/// still in progress.
/// </param>
internal sealed class OutboxTransactionInquiry(
    long? transactionId,
    Func<(MessageDeliveryKind Kind, Exception? Failure)> ask)
{
    private (MessageDeliveryKind Kind, Exception? Failure)? _answer;

    public long? TransactionId => transactionId;

    public (MessageDeliveryKind Kind, Exception? Failure) Ask() => _answer ??= ask();
}
