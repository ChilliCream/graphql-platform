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
    private readonly List<Entry> _written = [];
    private readonly List<Entry> _flaggedBySave = [];
    private Guid _transactionId;
    private bool _isExternalTransaction;
    private int _saveNumber;
    private int _saveRollbacks;

    public OutboxDeliveryNotifications()
    {
        s_anyCreated = true;
    }

    public static bool AnyCreated => s_anyCreated;

    public void Stage(object entity, MessageDeliveryObservers observers, MessageEnvelope envelope)
        => _staged.Add(
            entity,
            new Entry(observers, MessageEnvelope.CopyWithOwnedBody(envelope), entity));

    public void Forget(object entity)
    {
        if (_staged.Remove(entity, out var entry))
        {
            _saving.Remove(entry);
            entry.Report(MessageDeliveryKind.OutboxRolledBack);
        }
    }

    public void Saving(object entity, Guid transactionId)
    {
        if (_staged.TryGetValue(entity, out var entry))
        {
            entry.TransactionId = transactionId;
            _saving.Add(entry);
        }
    }

    public void SaveStarted()
    {
        _saveNumber++;
        _saveRollbacks = 0;
        _saving.Clear();
        _flaggedBySave.Clear();
    }

    public void Saved(DbContext context, Guid? externalTransactionId)
    {
        _flaggedBySave.Clear();
        ResolveReplacedTransaction(context);

        var transaction = context.Database.CurrentTransaction;

        foreach (var entry in _saving)
        {
            _staged.Remove(entry.Entity!);
            entry.IsOutcomeUnknown = false;

            if (transaction is not null)
            {
                Track(entry, transaction.TransactionId, externalTransactionId);
            }
            else
            {
                AfterSave(entry, context.GetSystemTransaction());
            }
        }

        _saving.Clear();
    }

    public void SaveFailed(DbContext context, bool rejected)
    {
        foreach (var entry in _flaggedBySave)
        {
            entry.IsOutcomeUnknown = false;
        }

        _flaggedBySave.Clear();
        ResolveReplacedTransaction(context);

        if (!rejected)
        {
            foreach (var entry in _saving)
            {
                entry.IsOutcomeUnknown = true;
            }
        }

        _saving.Clear();
    }

    public void Written(
        DbContext context,
        MessageDeliveryObservers observers,
        MessageEnvelope envelope,
        Guid transactionId,
        Guid? externalTransactionId)
    {
        ResolveReplacedTransaction(context);

        var entry = new Entry(observers, MessageEnvelope.CopyWithOwnedBody(envelope), null)
        {
            TransactionId = transactionId
        };

        Track(entry, transactionId, externalTransactionId);
    }

    public bool IsTracking(Guid transactionId)
        => _written.Count > 0 && _transactionId == transactionId;

    public void MarkOutcomeUnknown(DbContext context, Guid transactionId)
    {
        if (!IsTracking(transactionId))
        {
            ResolveReplacedTransaction(context);
            return;
        }

        foreach (var entry in _written)
        {
            entry.IsOutcomeUnknown = true;
        }
    }

    public void SavepointRolledBack(DbContext context, Guid transactionId, bool isSaving)
    {
        if (!IsTracking(transactionId))
        {
            ResolveReplacedTransaction(context);
            return;
        }

        var isSavepointOfSave = isSaving && _saveRollbacks++ == 0;

        if (!isSavepointOfSave)
        {
            _flaggedBySave.Clear();
        }

        foreach (var entry in _written)
        {
            if (entry.IsOutcomeUnknown)
            {
                continue;
            }

            entry.IsOutcomeUnknown = true;

            if (isSavepointOfSave && entry.SaveNumber != _saveNumber)
            {
                _flaggedBySave.Add(entry);
            }
        }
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
            entry.Report(
                !committed ? MessageDeliveryKind.OutboxRolledBack
                : entry.IsOutcomeUnknown ? MessageDeliveryKind.OutboxOutcomeUnknown
                : MessageDeliveryKind.OutboxCommitted);
        }

        _written.Clear();
    }

    public void Failed(DbContext context, Guid transactionId)
    {
        ResolveSaving(MessageDeliveryKind.OutboxOutcomeUnknown);

        if (!IsTracking(transactionId))
        {
            ResolveReplacedTransaction(context);
            return;
        }

        foreach (var entry in _written)
        {
            entry.Report(MessageDeliveryKind.OutboxOutcomeUnknown);
        }

        _written.Clear();
    }

    public void Abandon()
    {
        ResolveSaving(MessageDeliveryKind.OutboxOutcomeUnknown);

        foreach (var entry in _staged.Values)
        {
            entry.Report(
                entry.IsOutcomeUnknown
                    ? MessageDeliveryKind.OutboxOutcomeUnknown
                    : MessageDeliveryKind.OutboxRolledBack);
        }

        _staged.Clear();
        AbandonTransaction();
    }

    public static void AfterSave(
        MessageDeliveryObservers observers,
        MessageEnvelope envelope,
        Guid? transactionId,
        Transaction? ambient)
    {
        if (ambient is null)
        {
            observers.Report(new(
                MessageDeliveryKind.OutboxCommitted,
                Envelope: envelope,
                TransactionId: transactionId));
            return;
        }

        var entry = new Entry(observers, MessageEnvelope.CopyWithOwnedBody(envelope), null)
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

    private void Track(Entry entry, Guid transactionId, Guid? externalTransactionId)
    {
        _transactionId = transactionId;
        _isExternalTransaction = transactionId == externalTransactionId;
        entry.SaveNumber = _saveNumber;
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

    private void AbandonTransaction()
    {
        foreach (var entry in _written)
        {
            entry.Report(
                _isExternalTransaction || entry.IsOutcomeUnknown
                    ? MessageDeliveryKind.OutboxOutcomeUnknown
                    : MessageDeliveryKind.OutboxRolledBack);
        }

        _written.Clear();
    }

    private void ResolveSaving(MessageDeliveryKind kind)
    {
        foreach (var entry in _saving)
        {
            _staged.Remove(entry.Entity!);
            entry.Report(kind);
        }

        _saving.Clear();
    }

    private sealed class Entry(
        MessageDeliveryObservers observers,
        MessageEnvelope envelope,
        object? entity)
    {
        public object? Entity => entity;

        public Guid? TransactionId { get; set; }

        public bool IsOutcomeUnknown { get; set; }

        public int SaveNumber { get; set; }

        public void Report(MessageDeliveryKind kind)
            => observers.Report(new(kind, Envelope: envelope, TransactionId: TransactionId));
    }
}
