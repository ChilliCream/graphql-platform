using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Mocha.Middlewares;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Associates observed envelopes with the save and transaction that write them.
/// </summary>
internal sealed class OutboxDeliveryNotifications
{
    private static volatile bool s_anyCreated;

    private readonly Dictionary<object, Entry> _staged = [with(ReferenceEqualityComparer.Instance)];
    private readonly List<Entry> _saving = [];

    // The rows written in the current transaction, and the staged entries of a save that started in
    // it and did not succeed.
    private readonly List<Entry> _written = [];
    private Guid _transactionId;
    private bool _isExternalTransaction;
    private bool _isProbed;
    private HashSet<Guid>? _foundRows;
    private Exception? _probeFailure;

    public OutboxDeliveryNotifications()
    {
        s_anyCreated = true;
    }

    public static bool AnyCreated => s_anyCreated;

    public bool IsSavingRows => _saving.Count > 0;

    public Guid[] GetSavingRowIds() => [.. _saving.Select(entry => entry.RowId)];

    public void Stage(
        object entity,
        Guid rowId,
        MessageDeliveryObservers observers,
        MessageEnvelope envelope)
        => _staged.Add(
            entity,
            new Entry(observers, MessageEnvelope.CopyWithOwnedBody(envelope), rowId, entity));

    public void Forget(object entity)
    {
        if (_staged.Remove(entity, out var entry))
        {
            _saving.Remove(entry);
            _written.Remove(entry);
            entry.Report(MessageDeliveryKind.OutboxRolledBack);
        }
    }

    public void Saving(
        DbContext context,
        object entity,
        Guid transactionId,
        Guid? externalTransactionId)
    {
        if (!_staged.TryGetValue(entity, out var entry))
        {
            return;
        }

        ResolveReplacedTransaction(context);
        entry.TransactionId = transactionId;
        _saving.Add(entry);

        // Tracked before the save writes it, because a save that is stopped or cancelled may not
        // report back. The commit decides what became of the row.
        if (context.Database.CurrentTransaction is { } transaction)
        {
            _written.Remove(entry);
            Track(entry, transaction.TransactionId, externalTransactionId);
        }
    }

    public void SaveStarted() => _saving.Clear();

    public void Saved(DbContext context, Guid? externalTransactionId)
    {
        ResolveReplacedTransaction(context);

        var transaction = context.Database.CurrentTransaction;

        foreach (var entry in _saving)
        {
            Unstage(entry);

            if (transaction is not null)
            {
                _written.Remove(entry);
                Track(entry, transaction.TransactionId, externalTransactionId);
            }
            else
            {
                AfterSave(entry, context.GetSystemTransaction());
            }
        }

        _saving.Clear();
    }

    public void SaveFailed(DbContext context, Exception? exception, bool rejected)
    {
        ResolveReplacedTransaction(context);

        foreach (var entry in _saving)
        {
            if (entry.CommitFailure is { } commitFailure)
            {
                Unstage(entry);
                entry.Report(MessageDeliveryKind.OutboxOutcomeUnknown, commitFailure);
            }
            else if (!rejected && !_written.Contains(entry))
            {
                entry.IsOutcomeUnknown = true;
                entry.Failure = exception;
            }
        }

        _saving.Clear();
    }

    /// <summary>
    /// Resolves a cancelled save without a transaction with the rows that the database holds. A row
    /// that does not exist stays staged.
    /// </summary>
    /// <param name="foundRows">The saved rows that exist, or <c>null</c> when unknown.</param>
    /// <param name="failure">Why the rows cannot be read.</param>
    public void SaveCancelled(HashSet<Guid>? foundRows, Exception? failure)
    {
        foreach (var entry in _saving)
        {
            if (foundRows is null)
            {
                Unstage(entry);
                entry.Report(
                    MessageDeliveryKind.OutboxOutcomeUnknown,
                    entry.CommitFailure ?? failure);
            }
            else if (foundRows.Contains(entry.RowId))
            {
                Unstage(entry);
                entry.Report(MessageDeliveryKind.OutboxCommitted);
            }
            else
            {
                entry.IsOutcomeUnknown = false;
                entry.CommitFailure = null;
            }
        }

        _saving.Clear();
    }

    public void Written(
        DbContext context,
        MessageDeliveryObservers observers,
        MessageEnvelope envelope,
        Guid rowId,
        Guid transactionId,
        Guid? externalTransactionId)
    {
        ResolveReplacedTransaction(context);

        var entry = new Entry(observers, MessageEnvelope.CopyWithOwnedBody(envelope), rowId, null)
        {
            TransactionId = transactionId
        };

        Track(entry, transactionId, externalTransactionId);
    }

    /// <summary>
    /// Reports a written row whose insert the database rejected, and stops tracking it.
    /// </summary>
    public void InsertRejected(Guid rowId)
    {
        var index = _written.FindIndex(entry => entry.RowId == rowId);

        if (index >= 0)
        {
            var entry = _written[index];
            _written.RemoveAt(index);
            entry.Report(MessageDeliveryKind.OutboxRolledBack);
        }
    }

    public bool IsTracking(Guid transactionId)
        => _written.Count > 0 && _transactionId == transactionId;

    /// <summary>
    /// Returns the rows to look up before the current transaction commits, and discards the answer
    /// of an earlier commit.
    /// </summary>
    public Guid[] BeginProbe()
    {
        ClearProbe();

        return [.. _written.Select(entry => entry.RowId)];
    }

    /// <summary>
    /// Records what the database answered before the commit.
    /// </summary>
    /// <param name="foundRows">The rows the transaction holds, or <c>null</c> when unknown.</param>
    /// <param name="failure">Why a transaction that can still commit cannot be asked.</param>
    public void Probed(HashSet<Guid>? foundRows, Exception? failure)
    {
        _isProbed = true;
        _foundRows = foundRows;
        _probeFailure = failure;
    }

    public void Completed(DbContext context, Guid transactionId, bool committed)
    {
        if (!IsTracking(transactionId))
        {
            ResolveReplacedTransaction(context);
            return;
        }

        foreach (var entry in _written)
        {
            var isStaged = IsStaged(entry);

            if (committed && _probeFailure is not null)
            {
                Unstage(entry);
                entry.Report(MessageDeliveryKind.OutboxOutcomeUnknown, _probeFailure);
            }
            else if (committed && (_foundRows?.Contains(entry.RowId) ?? !isStaged))
            {
                Unstage(entry);
                entry.Report(MessageDeliveryKind.OutboxCommitted);
            }
            else if (!isStaged)
            {
                entry.Report(MessageDeliveryKind.OutboxRolledBack);
            }
        }

        ClearTransaction();
    }

    /// <summary>
    /// Resolves a commit that threw.
    /// </summary>
    /// <param name="context">The context whose transaction failed to commit.</param>
    /// <param name="transactionId">The identifier of the transaction.</param>
    /// <param name="exception">The exception of the commit.</param>
    /// <param name="rejected">Whether the database answered that it did not commit.</param>
    public void CommitFailed(
        DbContext context,
        Guid transactionId,
        Exception exception,
        bool rejected)
    {
        // A save without an explicit transaction commits before it ends, and can still be retried.
        if (!rejected)
        {
            foreach (var entry in _saving.Except(_written))
            {
                entry.CommitFailure = exception;
            }
        }

        if (!IsTracking(transactionId))
        {
            ResolveReplacedTransaction(context);
            return;
        }

        // Without an answer of the probe the commit was not sent and the transaction is still open.
        if (!_isProbed)
        {
            return;
        }

        foreach (var entry in _written)
        {
            if (!rejected && _foundRows?.Contains(entry.RowId) != false)
            {
                Unstage(entry);
                entry.Report(MessageDeliveryKind.OutboxOutcomeUnknown, exception);
            }
            else if (!IsStaged(entry))
            {
                entry.Report(MessageDeliveryKind.OutboxRolledBack);
            }
        }

        ClearTransaction();
    }

    public void Abandon()
    {
        AbandonTransaction();
        ResolveSaving(MessageDeliveryKind.OutboxOutcomeUnknown);

        foreach (var entry in _staged.Values)
        {
            if (entry.IsOutcomeUnknown)
            {
                entry.Report(MessageDeliveryKind.OutboxOutcomeUnknown, entry.Failure);
            }
            else
            {
                entry.Report(MessageDeliveryKind.OutboxRolledBack);
            }
        }

        _staged.Clear();
    }

    public static void AfterSave(
        MessageDeliveryObservers observers,
        MessageEnvelope envelope,
        Guid rowId,
        Guid? transactionId,
        Transaction? ambient)
    {
        var entry = new Entry(
            observers,
            ambient is null ? envelope : MessageEnvelope.CopyWithOwnedBody(envelope),
            rowId,
            null)
        {
            TransactionId = transactionId
        };

        AfterSave(entry, ambient);
    }

    private static void AfterSave(Entry entry, Transaction? ambient)
    {
        if (ambient is null)
        {
            entry.Report(MessageDeliveryKind.OutboxCommitted);
            return;
        }

        ambient.TransactionCompleted += (_, args) => entry.Report(
            args.Transaction?.TransactionInformation.Status switch
            {
                TransactionStatus.Committed => MessageDeliveryKind.OutboxCommitted,
                TransactionStatus.Aborted => MessageDeliveryKind.OutboxRolledBack,
                _ => MessageDeliveryKind.OutboxOutcomeUnknown
            });
    }

    private bool IsStaged(Entry entry)
        => entry.Entity is { } entity && _staged.ContainsKey(entity);

    private void Unstage(Entry entry)
    {
        if (entry.Entity is { } entity)
        {
            _staged.Remove(entity);
        }
    }

    private void Track(Entry entry, Guid transactionId, Guid? externalTransactionId)
    {
        _transactionId = transactionId;
        _isExternalTransaction = transactionId == externalTransactionId;
        _written.Add(entry);
    }

    private void ResolveReplacedTransaction(DbContext context)
    {
        if (_written.Count > 0
            && context.Database.CurrentTransaction?.TransactionId != _transactionId)
        {
            AbandonTransaction();
        }
    }

    // A transaction that ends unobserved rolled back, unless the application owns it outside
    // EF Core.
    private void AbandonTransaction()
    {
        foreach (var entry in _written)
        {
            if (_isExternalTransaction)
            {
                Unstage(entry);
                entry.Report(MessageDeliveryKind.OutboxOutcomeUnknown);
            }
            else if (!IsStaged(entry))
            {
                entry.Report(MessageDeliveryKind.OutboxRolledBack);
            }
        }

        ClearTransaction();
    }

    private void ClearTransaction()
    {
        _saving.RemoveAll(_written.Contains);
        _written.Clear();
        ClearProbe();
    }

    private void ClearProbe()
    {
        _isProbed = false;
        _foundRows = null;
        _probeFailure = null;
    }

    private void ResolveSaving(MessageDeliveryKind kind)
    {
        foreach (var entry in _saving)
        {
            Unstage(entry);
            entry.Report(kind);
        }

        _saving.Clear();
    }

    private sealed class Entry(
        MessageDeliveryObservers observers,
        MessageEnvelope envelope,
        Guid rowId,
        object? entity)
    {
        public Guid RowId => rowId;

        public object? Entity => entity;

        public Guid? TransactionId { get; set; }

        /// <summary>
        /// Gets or sets whether a failed save left unknown whether it wrote the staged entity.
        /// </summary>
        public bool IsOutcomeUnknown { get; set; }

        /// <summary>
        /// Gets or sets the exception of the save that left the outcome unknown.
        /// </summary>
        public Exception? Failure { get; set; }

        /// <summary>
        /// Gets or sets why the commit of the save in progress has no known outcome.
        /// </summary>
        public Exception? CommitFailure { get; set; }

        public void Report(MessageDeliveryKind kind, Exception? exception = null)
            => observers.Report(
                new(kind, Envelope: envelope, Exception: exception, TransactionId: TransactionId)
                {
                    OutboxRowId = rowId
                });
    }
}
