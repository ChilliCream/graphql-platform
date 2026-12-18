using System.Runtime.CompilerServices;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Mocha.Middlewares;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Associates observed envelopes with the save and transaction that write them.
/// </summary>
internal sealed class OutboxDeliveryNotifications
{
    private readonly ConditionalWeakTable<object, Entry> _staged = [];
    private readonly List<Entry> _saving = [];
    private readonly List<Entry> _written = [];
    private readonly List<(Guid TransactionId, int Count)> _savepoints = [];

    public void Stage(object entity, MessageDeliveryObservers observers, MessageEnvelope envelope)
        => _staged.Add(entity, new Entry(observers, MessageEnvelope.CopyWithOwnedBody(envelope)));

    public void Forget(object entity)
    {
        if (_staged.TryGetValue(entity, out var entry))
        {
            _staged.Remove(entity);
            _saving.Remove(entry);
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

    public void Saved(DbContext context, bool succeeded)
    {
        if (succeeded)
        {
            foreach (var entry in _saving)
            {
                if (context.Database.CurrentTransaction is not null)
                {
                    TrackTransaction(entry);
                }
                else
                {
                    AfterSave(entry.Observers, entry.Envelope, entry.TransactionId, context.GetSystemTransaction());
                }
            }

            _staged.Clear();
        }

        _saving.Clear();
    }

    public void Written(
        MessageDeliveryObservers observers,
        MessageEnvelope envelope,
        Guid transactionId)
        => TrackTransaction(new Entry(observers, MessageEnvelope.CopyWithOwnedBody(envelope))
        {
            TransactionId = transactionId
        });

    private void TrackTransaction(Entry entry)
    {
        // A transaction disposed without a completion callback is no longer observable.
        if (_written.Count > 0 && _written[0].TransactionId != entry.TransactionId)
        {
            _written.Clear();
        }

        _savepoints.RemoveAll(s => s.TransactionId != entry.TransactionId);
        _written.Add(entry);
    }

    public void SavepointCreated(Guid transactionId)
    {
        _savepoints.RemoveAll(s => s.TransactionId != transactionId);
        _savepoints.Add((transactionId, WrittenIn(transactionId)));
    }

    public void SavepointReleased(Guid transactionId)
    {
        if (_savepoints.Count > 0 && _savepoints[^1].TransactionId == transactionId)
        {
            _savepoints.RemoveAt(_savepoints.Count - 1);
        }
    }

    public void RolledBackToSavepoint(Guid transactionId)
    {
        if (_savepoints.Count == 0 || _savepoints[^1].TransactionId != transactionId)
        {
            return;
        }

        var count = _savepoints[^1].Count;
        if (WrittenIn(transactionId) <= count)
        {
            return;
        }

        foreach (var entry in _written.Skip(count))
        {
            entry.Notify(committed: false);
        }

        _written.RemoveRange(count, _written.Count - count);
    }

    private int WrittenIn(Guid transactionId)
        => _written.Count > 0 && _written[0].TransactionId == transactionId ? _written.Count : 0;

    public void Completed(Guid transactionId, bool committed)
    {
        // An implicit EF transaction ends before the save completes.
        foreach (var entry in _saving)
        {
            entry.Notify(committed);
        }

        if (committed)
        {
            _saving.Clear();
        }

        if (_written.Count > 0 && _written[0].TransactionId == transactionId)
        {
            foreach (var entry in _written)
            {
                entry.Notify(committed);
            }

            _written.Clear();
        }

        _savepoints.RemoveAll(s => s.TransactionId == transactionId);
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

        var entry = new Entry(observers, MessageEnvelope.CopyWithOwnedBody(envelope))
        {
            TransactionId = transactionId
        };
        ambient.TransactionCompleted += (_, args) =>
        {
            var status = args.Transaction?.TransactionInformation.Status;
            if (status is TransactionStatus.Committed or TransactionStatus.Aborted)
            {
                entry.Notify(status == TransactionStatus.Committed);
            }
        };
    }

    private sealed class Entry(MessageDeliveryObservers observers, MessageEnvelope envelope)
    {
        public MessageDeliveryObservers Observers => observers;

        public MessageEnvelope Envelope => envelope;

        public Guid? TransactionId { get; set; }

        public void Notify(bool committed)
            => observers.Report(new(
                committed ? MessageDeliveryKind.OutboxCommitted : MessageDeliveryKind.OutboxRolledBack,
                Envelope: envelope,
                TransactionId: TransactionId));
    }
}
