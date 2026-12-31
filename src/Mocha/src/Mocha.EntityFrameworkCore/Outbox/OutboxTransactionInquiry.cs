namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Asks the database what became of the transaction that wrote an outbox row. It does not throw.
/// </summary>
/// <returns>
/// <see cref="MessageDeliveryKind.OutboxCommitted"/>,
/// <see cref="MessageDeliveryKind.OutboxRolledBack"/>, or
/// <see cref="MessageDeliveryKind.OutboxOutcomeUnknown"/>, which has no failure when the
/// transaction is still in progress.
/// </returns>
internal delegate (MessageDeliveryKind Kind, Exception? Failure) OutboxTransactionInquiry();
