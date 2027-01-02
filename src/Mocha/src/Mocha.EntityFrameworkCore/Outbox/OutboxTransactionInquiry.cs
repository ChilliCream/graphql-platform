namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Asks the database what became of one of its transactions, and keeps the answer unless the
/// transaction is still in progress.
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

    public (MessageDeliveryKind Kind, Exception? Failure) Ask()
    {
        if (_answer is { } kept)
        {
            return kept;
        }

        var answer = ask();

        // A transaction that is still in progress can end later.
        if (answer is not (MessageDeliveryKind.OutboxOutcomeUnknown, null))
        {
            _answer = answer;
        }

        return answer;
    }
}
