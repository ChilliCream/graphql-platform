using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// The outbox state of a single DbContext instance.
/// </summary>
internal sealed class DbContextOutboxState : IResettableService, IDisposable
{
    private Transaction? _systemTransaction;
    private Guid _systemTransactionId;

    /// <summary>
    /// Gets or sets whether the context holds outbox messages that are staged, or written in a transaction,
    /// and not committed yet.
    /// </summary>
    public bool HasUncommittedMessages { get; set; }

    /// <summary>
    /// Gets or sets whether the context holds staged outbox messages that no save has written yet.
    /// </summary>
    public bool HasStagedMessages { get; set; }

    public int Version { get; private set; }

    /// <summary>
    /// Returns the identifier that the outbox messages written in the current transaction of the context
    /// share. The first call in a <see cref="Transaction"/> makes <paramref name="candidate"/> its identifier,
    /// and without a transaction the result is <paramref name="candidate"/>.
    /// </summary>
    /// <param name="context">The context that writes the outbox messages.</param>
    /// <param name="candidate">The identifier to use when the transaction has none yet.</param>
    public Guid GetTransactionId(DbContext context, Guid candidate)
    {
        if (context.Database.CurrentTransaction is { } transaction)
        {
            return transaction.TransactionId;
        }

        if (context.GetSystemTransaction() is { } systemTransaction)
        {
            if (_systemTransaction != systemTransaction)
            {
                _systemTransaction = systemTransaction;
                _systemTransactionId = candidate;
            }

            return _systemTransactionId;
        }

        return candidate;
    }

    public void ResetState()
    {
        Version++;
        HasUncommittedMessages = false;
        HasStagedMessages = false;
        _systemTransaction = null;
        _systemTransactionId = Guid.Empty;
    }

    public Task ResetStateAsync(CancellationToken cancellationToken)
    {
        ResetState();
        return Task.CompletedTask;
    }

    public void Dispose() => ResetState();
}
