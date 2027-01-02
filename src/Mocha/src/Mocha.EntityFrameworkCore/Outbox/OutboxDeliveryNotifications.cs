using System.Collections.Concurrent;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Mocha.EntityFrameworkCore.Properties;
using Mocha.Middlewares;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Associates observed envelopes with the save and transaction that write them, and scheduled
/// messages with the transaction that stores or cancels them.
/// </summary>
internal sealed class OutboxDeliveryNotifications
{
    private static volatile bool s_anyCreated;

    // The scheduled rows that ambient transactions stored or cancelled, by row id. All contexts of
    // the process share it, because one transaction can span several of them.
    private static readonly ConcurrentDictionary<Guid, Entry> s_ambientSchedules = new();

    private readonly DbContextOutboxState _state;
    private readonly Dictionary<object, Entry> _staged = [with(ReferenceEqualityComparer.Instance)];
    private readonly List<Entry> _saving = [];

    // The rows written in the current transaction, and the staged entries of a save that started in
    // it and did not succeed.
    private readonly List<Entry> _written = [];

    private Guid _transactionId;
    private bool _isExternalTransaction;
    private bool _isAsking;

    // The rows the question before the commit was about, without the ones written since.
    private readonly HashSet<Guid> _asked = [];
    private HashSet<Guid>? _foundRows;
    private Exception? _probeFailure;
    private Guid? _uncertainTransactionId;
    private bool _isSessionLost;

    // The concurrency conflict of a save, until a callback says how that save ended.
    private Conflict? _conflict;

    public OutboxDeliveryNotifications(DbContextOutboxState state)
    {
        _state = state;
        s_anyCreated = true;
    }

    public static bool AnyCreated => s_anyCreated;

    public bool IsSavingRows => _saving.Count > 0;

    public bool HasStagedEntries => _staged.Count > 0;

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

        // The replaced transaction can be the one of a save that threw a conflict.
        if (!_state.IsSaving)
        {
            return;
        }

        entry.TransactionId = transactionId;
        entry.Inquiry = _state.SaveInquiry;
        _saving.Add(entry);

        // Tracked before the save writes it, because a save that is stopped or cancelled may not
        // report back. The commit decides what became of the row.
        if (context.Database.CurrentTransaction is { } transaction)
        {
            _written.Remove(entry);
            Track(entry, transaction.TransactionId, externalTransactionId);
        }
    }

    /// <summary>
    /// Gives the rows of the save in progress that have no inquiry the one that was made for them.
    /// </summary>
    public void Attach(OutboxTransactionInquiry inquiry)
    {
        foreach (var entry in _saving)
        {
            entry.Inquiry ??= inquiry;
        }
    }

    public void SaveStarted()
    {
        SettleConflict();
        _saving.Clear();
        _isSessionLost = false;
    }

    /// <summary>
    /// Records that a cancelled command of the save lost the database session without an answer.
    /// </summary>
    public void SessionLost() => _isSessionLost = true;

    public void Saved(DbContext context, Guid? externalTransactionId)
    {
        _conflict = null;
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
        _conflict = null;
        ResolveReplacedTransaction(context);
        FailSaving(context.Database.CurrentTransaction?.TransactionId, exception, rejected);
    }

    /// <summary>
    /// Records a concurrency conflict of the save in progress, which an interceptor can still
    /// suppress. When no callback of the save follows, the conflict was thrown and the save failed.
    /// </summary>
    /// <param name="exception">The conflict.</param>
    /// <param name="transactionId">The database transaction of the save.</param>
    /// <param name="isInOwnTransaction">
    /// Whether the save started without an explicit, external or ambient transaction.
    /// </param>
    public void Conflicted(Exception exception, Guid? transactionId, bool isInOwnTransaction)
        => _conflict = new(
            exception,
            transactionId,
            // A conflict does not make a row uncertain that is written after it.
            transactionId is { } id && IsTracking(id),
            isInOwnTransaction);

    /// <summary>
    /// Resolves a cancelled save without a transaction with the rows that the database holds. A row
    /// that does not exist stays staged, unless the session of the save did not answer.
    /// </summary>
    /// <param name="foundRows">The saved rows that exist, or <c>null</c> when unknown.</param>
    /// <param name="failure">Why the rows cannot be read.</param>
    public void SaveCancelled(HashSet<Guid>? foundRows, Exception? failure)
    {
        _conflict = null;

        foreach (var entry in _saving)
        {
            if (foundRows?.Contains(entry.RowId) == true)
            {
                Unstage(entry);
                entry.Report(MessageDeliveryKind.OutboxCommitted);
            }
            // A missing row is an answer only when the session that ran the save answered.
            else if (foundRows is null || entry.CommitFailure is not null || _isSessionLost)
            {
                Unstage(entry);
                entry.Report(
                    MessageDeliveryKind.OutboxOutcomeUnknown,
                    entry.CommitFailure
                        ?? failure
                        ?? new OperationCanceledException(
                            EntityFrameworkResources
                                .OutboxDeliveryNotifications_SaveCancelled_NotAnswered));
            }
        }

        _saving.Clear();
    }

    /// <summary>
    /// Tracks the storing or cancelling of a scheduled message before its statement runs.
    /// <see cref="EndSchedule"/> says whether the statement changed the row.
    /// </summary>
    public Entry BeginSchedule(
        DbContext context,
        MessageDeliveryObservers observers,
        TrackedWrite write,
        Guid rowId,
        string token,
        Guid transactionId,
        Guid? externalTransactionId,
        OutboxTransactionInquiry? inquiry)
    {
        ResolveReplacedTransaction(context);

        var entry = new Entry(observers, null, rowId, null)
        {
            Write = write,
            Token = token,
            TransactionId = transactionId,
            Inquiry = inquiry
        };

        // A token that the transaction already stored or cancelled keeps its one outcome.
        if (context.Database.CurrentTransaction is not null
            && FindSchedule(rowId, transactionId) is null)
        {
            Track(entry, transactionId, externalTransactionId);
        }

        return entry;
    }

    /// <summary>
    /// Ends the tracking that <see cref="BeginSchedule"/> started, once the statement ran or failed.
    /// </summary>
    public void EndSchedule(DbContext context, Entry entry, bool changed)
    {
        if (!changed)
        {
            // Removes only an entry that was tracked for this statement.
            _written.Remove(entry);
            return;
        }

        var tracked = FindSchedule(entry.RowId, entry.TransactionId);

        if (tracked is null)
        {
            if (context.Database.CurrentTransaction is null
                && context.GetSystemTransaction() is { } ambient)
            {
                s_ambientSchedules[entry.RowId] = entry;
                ambient.TransactionCompleted +=
                    (_, _) => s_ambientSchedules.TryRemove(new(entry.RowId, entry));
                AfterSave(entry, ambient);
            }
        }
        else if (tracked != entry)
        {
            tracked.IsCancelled |= tracked.Write == TrackedWrite.ScheduledRow
                && entry.Write == TrackedWrite.CancelledRow;
            _asked.Remove(entry.RowId);
        }
    }

    public void Written(
        DbContext context,
        MessageDeliveryObservers observers,
        MessageEnvelope envelope,
        Guid rowId,
        Guid transactionId,
        Guid? externalTransactionId,
        OutboxTransactionInquiry? inquiry)
    {
        ResolveReplacedTransaction(context);

        var entry = new Entry(observers, MessageEnvelope.CopyWithOwnedBody(envelope), rowId, null)
        {
            TransactionId = transactionId,
            Inquiry = inquiry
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

    /// <summary>
    /// Records that an insert failed without an answer, so a transaction that commits may not
    /// hold its row.
    /// </summary>
    public void InsertUnanswered(Guid rowId, Exception exception)
    {
        if (_written.Find(entry => entry.RowId == rowId) is { } written)
        {
            written.RowFailure = exception;
        }
    }

    public bool IsTracking(Guid transactionId)
        => _written.Count > 0 && _transactionId == transactionId;

    /// <summary>
    /// Returns whether rows are tracked in a transaction that the application can end without
    /// EF Core.
    /// </summary>
    public bool IsTrackingExternal(Guid transactionId)
        => IsTracking(transactionId) && _isExternalTransaction;

    public TrackedRows GetWrittenRows()
    {
        return new(
            RowIds(TrackedWrite.OutboxRow),
            RowIds(TrackedWrite.ScheduledRow),
            RowIds(TrackedWrite.CancelledRow));

        Guid[] RowIds(TrackedWrite write)
            => [.. _written.Where(entry => entry.Write == write).Select(entry => entry.RowId)];
    }

    /// <summary>
    /// Records which tracked rows of an external transaction a rollback to a savepoint kept.
    /// </summary>
    /// <param name="currentTransactionId">
    /// The id the database gives the current transaction, or <c>null</c> when unknown.
    /// </param>
    /// <param name="foundRows">
    /// The rows whose write the transaction holds, or <c>null</c> when unknown.
    /// </param>
    /// <param name="failure">Why the rows cannot be read.</param>
    public void RolledBackToSavepoint(
        long? currentTransactionId,
        HashSet<Guid>? foundRows,
        Exception? failure)
    {
        foreach (var entry in _written.ToArray())
        {
            if (foundRows is null)
            {
                entry.RowFailure = failure;
            }
            else if (foundRows.Contains(entry.RowId))
            {
                entry.IsCancelled = false;
            }
            // A missing row of another database transaction says nothing about that transaction,
            // and an earlier savepoint can still restore a cancelled row.
            else if (entry.Inquiry?.TransactionId != currentTransactionId || entry.IsCancelled)
            {
                continue;
            }
            else if (IsStaged(entry))
            {
                // A later save can still write the staged entity.
                entry.IsDiscarded = true;
            }
            else
            {
                _written.Remove(entry);
                entry.Report(MessageDeliveryKind.OutboxRolledBack);
            }
        }
    }

    /// <summary>
    /// Releases the rows of a transaction that the context no longer uses.
    /// </summary>
    /// <param name="transactionId">The identifier of the transaction that replaces it.</param>
    public void Replaced(Guid transactionId)
    {
        if (_written.Count > 0 && _transactionId != transactionId)
        {
            AbandonTransaction();
        }
    }

    /// <summary>
    /// Records that a rollback to a savepoint, or an insert or save that did not succeed, may have
    /// discarded tracked rows.
    /// </summary>
    /// <remarks>
    /// A savepoint rollback by raw SQL or directly on the <c>NpgsqlTransaction</c> raises no
    /// EF Core event and is missed. Under SERIALIZABLE, where the rows are not read, a row that
    /// such a rollback discarded is reported as committed.
    /// </remarks>
    public void MarkUncertain(Guid transactionId)
    {
        if (IsTracking(transactionId))
        {
            _uncertainTransactionId = transactionId;
        }
    }

    /// <summary>
    /// Returns the rows to look up before the current transaction commits, and discards the answer
    /// of an earlier commit.
    /// </summary>
    public TrackedRows BeginProbe()
    {
        SettleConflict(_transactionId);
        ClearProbe();
        _isAsking = true;
        _asked.UnionWith(_written.Select(entry => entry.RowId));

        return GetWrittenRows();
    }

    /// <summary>
    /// Returns the rows whose write the current transaction holds when its tables cannot be read,
    /// or <c>null</c> when that is uncertain. A staged entry needs an answer about its id, so it is
    /// not among them.
    /// </summary>
    public HashSet<Guid>? GetRowsWithoutReading()
        => _uncertainTransactionId == _transactionId
            ? null
            : [
                .. _written
                    .Where(entry => !IsStaged(entry) && !entry.IsCancelled)
                    .Select(entry => entry.RowId)
            ];

    /// <summary>
    /// Records what the database answered before the commit.
    /// </summary>
    /// <param name="foundRows">
    /// The rows whose write the transaction holds, or <c>null</c> when unknown.
    /// </param>
    /// <param name="failure">Why a transaction that can still commit cannot be asked.</param>
    public void Probed(HashSet<Guid>? foundRows, Exception? failure)
    {
        _isAsking = false;
        _foundRows = foundRows;
        _probeFailure = failure;
    }

    public void Completed(DbContext context, Guid transactionId, bool committed)
    {
        SettleConflict(transactionId);

        if (!IsTracking(transactionId))
        {
            ResolveReplacedTransaction(context);
            return;
        }

        foreach (var entry in _written)
        {
            var isStaged = IsStaged(entry);

            if (committed && _probeFailure is not null && _asked.Contains(entry.RowId))
            {
                Unstage(entry);
                entry.Report(MessageDeliveryKind.OutboxOutcomeUnknown, _probeFailure);
            }
            else if (committed && (Find(entry) ?? !isStaged))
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
        // A save that threw a conflict is over, so the failed commit is not about its rows. The
        // failed commit of its own transaction shows that the conflict was suppressed.
        if (_conflict is { IsInOwnTransaction: true } own && own.TransactionId == transactionId)
        {
            _conflict = null;
        }
        else
        {
            SettleConflict();
        }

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

        // A question that did not end means the commit was not sent and the transaction is open.
        if (_isAsking)
        {
            return;
        }

        foreach (var entry in _written)
        {
            if (!rejected && Find(entry) != false)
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
        SettleConflict();
        AbandonTransaction();
        ResolveStoppedSave();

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
        Transaction? ambient,
        OutboxTransactionInquiry? inquiry)
    {
        var entry = new Entry(
            observers,
            ambient is null ? envelope : MessageEnvelope.CopyWithOwnedBody(envelope),
            rowId,
            null)
        {
            TransactionId = transactionId,
            Inquiry = inquiry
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

        ambient.TransactionCompleted += (_, args) =>
        {
            var (kind, failure) = args.Transaction?.TransactionInformation.Status switch
            {
                // No message is left, however the transaction ended.
                _ when entry.IsCancelled => (MessageDeliveryKind.OutboxRolledBack, null),
                TransactionStatus.Committed => AskAfterCommit(entry),
                TransactionStatus.Aborted => (MessageDeliveryKind.OutboxRolledBack, null),
                _ => (
                    MessageDeliveryKind.OutboxOutcomeUnknown,
                    new InvalidOperationException(
                        EntityFrameworkResources
                            .OutboxDeliveryNotifications_AfterSave_TransactionInDoubt))
            };

            entry.Report(kind, failure);
        };
    }

    // The database can have rolled back a transaction that completes as committed.
    private static (MessageDeliveryKind Kind, Exception? Failure) AskAfterCommit(Entry entry)
    {
        var (kind, failure) = Ask(entry);

        if (kind == MessageDeliveryKind.OutboxOutcomeUnknown)
        {
            failure ??= new InvalidOperationException(
                EntityFrameworkResources
                    .OutboxDeliveryNotifications_AskAfterCommit_TransactionInProgress);
        }

        return (kind, failure);
    }

    private static (MessageDeliveryKind Kind, Exception? Failure) Ask(Entry entry)
        => entry.Inquiry?.Ask()
            ?? (
                MessageDeliveryKind.OutboxOutcomeUnknown,
                new InvalidOperationException(
                    EntityFrameworkResources.OutboxDeliveryNotifications_Ask_TransactionIdNotRead));

    private void FailSaving(Guid? transactionId, Exception? exception, bool rejected)
    {
        if (transactionId is { } id)
        {
            MarkUncertain(id);
        }

        foreach (var entry in _saving)
        {
            if (entry.CommitFailure is { } commitFailure)
            {
                Unstage(entry);
                entry.Report(MessageDeliveryKind.OutboxOutcomeUnknown, commitFailure);
            }
            else if (rejected)
            {
                // The database did not keep the row, so the transaction does not hold it.
                _written.Remove(entry);
            }
            else if (_written.Contains(entry))
            {
                entry.Failure = exception;
            }
            else
            {
                entry.IsOutcomeUnknown = true;
                entry.Failure = exception ?? SaveStopped();
            }
        }

        _saving.Clear();
    }

    // EF Core does not commit its own transaction when it throws a conflict, so the database kept
    // no row of a save that had no other transaction.
    private void SettleConflict()
    {
        if (_conflict is { } conflict)
        {
            _conflict = null;
            _state.EndSave(succeeded: false);
            FailSaving(
                conflict.HasTrackedRows ? conflict.TransactionId : null,
                conflict.Exception,
                conflict.IsInOwnTransaction);
        }
    }

    // Settles a conflict before its transaction is asked about its rows, or ends.
    private void SettleConflict(Guid transactionId)
    {
        if (_conflict is { HasTrackedRows: true } conflict
            && conflict.TransactionId == transactionId)
        {
            SettleConflict();
        }
    }

    private bool IsStaged(Entry entry)
        => entry.Entity is { } entity && _staged.ContainsKey(entity);

    // Whether the database holds the write of the row, or null when it did not say.
    private bool? Find(Entry entry)
        => _asked.Contains(entry.RowId) ? _foundRows?.Contains(entry.RowId)
            // A row that was cancelled after the question is gone.
            : entry.IsCancelled ? false
            : null;

    private Entry? FindSchedule(Guid rowId, Guid? transactionId)
        => _written.Find(entry => entry.RowId == rowId)
            ?? (s_ambientSchedules.TryGetValue(rowId, out var ambient)
                && ambient.TransactionId == transactionId
                    ? ambient
                    : null);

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
        entry.IsDiscarded = false;
        entry.RowFailure = null;
        _written.Add(entry);
        _asked.Remove(entry.RowId);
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
    // EF Core, where the database is asked. A staged entry is reported by its next save or with
    // the disposal of the context.
    private void AbandonTransaction()
    {
        SettleConflict(_transactionId);

        foreach (var entry in _written)
        {
            if (_isExternalTransaction)
            {
                ReleaseExternal(entry);
            }
            else if (!IsStaged(entry))
            {
                entry.Report(MessageDeliveryKind.OutboxRolledBack);
            }
        }

        ClearTransaction();
    }

    private void ReleaseExternal(Entry entry)
    {
        var (kind, failure) = Ask(entry);

        // The transaction can have committed without the row.
        if (kind != MessageDeliveryKind.OutboxRolledBack && entry.RowFailure is not null)
        {
            (kind, failure) = (MessageDeliveryKind.OutboxOutcomeUnknown, entry.RowFailure);
        }
        else if (entry.IsCancelled)
        {
            (kind, failure) = (MessageDeliveryKind.OutboxRolledBack, null);
        }

        if (!IsStaged(entry))
        {
            entry.Report(kind, failure);
        }
        else if (kind != MessageDeliveryKind.OutboxRolledBack && !entry.IsDiscarded)
        {
            entry.IsOutcomeUnknown = true;
            // A commit does not tell whether the save that did not succeed wrote the row.
            entry.Failure ??= kind == MessageDeliveryKind.OutboxCommitted ? SaveStopped() : failure;
        }
    }

    private void ClearTransaction()
    {
        _saving.RemoveAll(_written.Contains);
        _written.Clear();
        ClearProbe();
    }

    private void ClearProbe()
    {
        _isAsking = false;
        _asked.Clear();
        _foundRows = null;
        _probeFailure = null;
    }

    // EF Core reports neither a success nor a failure for a save that an interceptor stopped.
    private void ResolveStoppedSave()
    {
        foreach (var entry in _saving)
        {
            Unstage(entry);
            entry.Report(
                MessageDeliveryKind.OutboxOutcomeUnknown,
                entry.Failure ?? entry.CommitFailure ?? SaveStopped());
        }

        _saving.Clear();
    }

    private static InvalidOperationException SaveStopped()
        => new(EntityFrameworkResources.OutboxDeliveryNotifications_SaveStopped);

    internal sealed class Entry(
        MessageDeliveryObservers observers,
        MessageEnvelope? envelope,
        Guid rowId,
        object? entity)
    {
        public Guid RowId => rowId;

        public object? Entity => entity;

        /// <summary>
        /// Gets what the entry wrote, which also names the table of the row.
        /// </summary>
        public TrackedWrite Write { get; init; }

        /// <summary>
        /// Gets the token of the scheduled message, or <c>null</c> for an outbox row.
        /// </summary>
        public string? Token { get; init; }

        /// <summary>
        /// Gets or sets whether the transaction that stored the scheduled message cancelled it.
        /// </summary>
        public bool IsCancelled { get; set; }

        public Guid? TransactionId { get; set; }

        /// <summary>
        /// Gets or sets how the database is asked about an ambient or external transaction.
        /// </summary>
        public OutboxTransactionInquiry? Inquiry { get; set; }

        /// <summary>
        /// Gets or sets whether a savepoint rollback discarded the row of the staged entity.
        /// </summary>
        public bool IsDiscarded { get; set; }

        /// <summary>
        /// Gets or sets why it is unknown whether the external transaction holds the row.
        /// </summary>
        public Exception? RowFailure { get; set; }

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

        /// <summary>
        /// Reports the outcome, which is given as an outbox kind also for a scheduled message.
        /// </summary>
        public void Report(MessageDeliveryKind kind, Exception? exception = null)
            => observers.Report(
                Token is null
                    ? new(kind, Envelope: envelope, Exception: exception, TransactionId: TransactionId)
                    {
                        OutboxRowId = rowId
                    }
                    : new(
                        ToScheduleKind(kind),
                        Exception: exception,
                        Token: Token,
                        TransactionId: TransactionId));

        private static MessageDeliveryKind ToScheduleKind(MessageDeliveryKind kind)
            => kind switch
            {
                MessageDeliveryKind.OutboxCommitted => MessageDeliveryKind.ScheduleCommitted,
                MessageDeliveryKind.OutboxRolledBack => MessageDeliveryKind.ScheduleRolledBack,
                _ => MessageDeliveryKind.ScheduleOutcomeUnknown
            };
    }

    private sealed record Conflict(
        Exception Exception,
        Guid? TransactionId,
        bool HasTrackedRows,
        bool IsInOwnTransaction);
}

/// <summary>
/// What a tracked row stands for: an inserted outbox row, an inserted scheduled message or a
/// deleted one.
/// </summary>
internal enum TrackedWrite
{
    OutboxRow,
    ScheduledRow,
    CancelledRow
}

/// <summary>
/// The tracked rows of a transaction, by what was written. The transaction holds the write of an
/// inserted row that exists and of a cancelled row that does not.
/// </summary>
internal readonly record struct TrackedRows(Guid[] Outbox, Guid[] Scheduled, Guid[] Cancelled);
