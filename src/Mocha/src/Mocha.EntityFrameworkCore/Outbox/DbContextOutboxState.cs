using System.Data.Common;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Mocha.Middlewares;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// The outbox state of a single DbContext instance, and what is tracked of its transactions for the
/// outbox and the scheduler.
/// </summary>
internal sealed class DbContextOutboxState : IResettableService, IDisposable
{
    /// <summary>
    /// The <see cref="Transaction"/> that <see cref="_systemTransactionId"/> was computed for. <c>null</c> means
    /// no identifier is cached.
    /// </summary>
    private Transaction? _systemTransaction;

    /// <summary>
    /// The cached identifier of <see cref="_systemTransaction"/>, so that it is computed once for all messages
    /// the context writes in that transaction.
    /// </summary>
    private Guid _systemTransactionId;

    /// <summary>
    /// The identifier shared by the outbox messages of the save in progress. <c>null</c> means no save is in
    /// progress or the save has not written an outbox message yet.
    /// </summary>
    private Guid? _saveTransactionId;

    /// <summary>
    /// The inquiries of the ambient transactions the context wrote in, with the connection each id
    /// was read on. A <see cref="TransactionScope"/> can suspend one transaction for another.
    /// </summary>
    private readonly Dictionary<
        Transaction,
        (TransactionInformation State, DbConnection Connection, OutboxTransactionInquiry Inquiry)>
        _ambientInquiries = [];

    /// <summary>
    /// The last inquiry of an external transaction, with the connection its id was read on.
    /// </summary>
    private (OutboxTransactionInquiry Inquiry, DbConnection Connection)? _externalInquiry;

    /// <summary>
    /// Gets or sets whether the context holds outbox messages that are staged, or written in a transaction,
    /// and not committed yet.
    /// </summary>
    public bool HasUncommittedMessages { get; set; }

    /// <summary>
    /// Gets or sets whether the context holds staged outbox messages that no save has written yet.
    /// </summary>
    public bool HasStagedMessages { get; set; }

    /// <summary>
    /// Gets or sets whether a commit that wrote outbox messages leaves the outbox processor unsignaled.
    /// </summary>
    public bool SuppressCommitSignal { get; set; }

    /// <summary>
    /// Gets or sets whether a transaction that wrote outbox messages committed without signaling the outbox
    /// processor because <see cref="SuppressCommitSignal"/> was set.
    /// </summary>
    public bool HasUnsignaledCommit { get; set; }

    /// <summary>
    /// Gets whether a save of the context is in progress.
    /// </summary>
    public bool IsSaving { get; private set; }

    /// <summary>
    /// Gets the identifier of the database transaction that was active when the last save started,
    /// if any.
    /// </summary>
    public Guid? SaveDatabaseTransactionId { get; private set; }

    public int Version { get; private set; }

    public OutboxDeliveryNotifications? Notifications { get; set; }

    public Guid? ExternalTransactionId { get; set; }

    /// <summary>
    /// Gets or sets how the database is asked about the ambient or external transaction of the
    /// save in progress.
    /// </summary>
    public OutboxTransactionInquiry? SaveInquiry { get; set; }

    /// <summary>
    /// Returns the inquiry of the current ambient transaction, or <c>null</c> when its id has to be
    /// read. An external transaction can be replaced without EF Core, so its id is always read.
    /// </summary>
    public OutboxTransactionInquiry? FindInquiry(DbContext context)
        => context.Database.CurrentTransaction is null
            && context.GetSystemTransaction() is { } ambient
            && _ambientInquiries.TryGetValue(ambient, out var read)
            && read.Connection == context.Database.GetDbConnection()
                ? read.Inquiry
                : null;

    /// <summary>
    /// Returns the inquiry to use for an id that was just read, which for an external transaction
    /// is the earlier one when it is about the same database transaction.
    /// </summary>
    public OutboxTransactionInquiry ShareInquiry(
        DbContext context,
        OutboxTransactionInquiry inquiry)
    {
        var connection = context.Database.GetDbConnection();

        if (context.Database.CurrentTransaction is null
            && context.GetSystemTransaction() is { } ambient)
        {
            foreach (var (transaction, read) in _ambientInquiries)
            {
                if (read.State.Status != TransactionStatus.Active)
                {
                    _ambientInquiries.Remove(transaction);
                }
            }

            // A read that failed, as in an aborted transaction, is read again by the next save.
            if (inquiry.TransactionId is not null)
            {
                _ambientInquiries[ambient] = (ambient.TransactionInformation, connection, inquiry);
            }

            return inquiry;
        }

        if (_externalInquiry is { } last
            && last.Connection == connection
            && inquiry.TransactionId is { } id
            && last.Inquiry.TransactionId == id)
        {
            return last.Inquiry;
        }

        _externalInquiry = (inquiry, connection);

        return inquiry;
    }

    public void ObserveEntry(
        EntityEntry entry,
        Guid rowId,
        MessageDeliveryObservers observers,
        MessageEnvelope envelope)
    {
        Notifications ??= new OutboxDeliveryNotifications(this);
        Notifications.Stage(entry.Entity, rowId, observers, envelope);
        if (_saveTransactionId is { } id)
        {
            Notifications.Saving(entry.Context, entry.Entity, id, ExternalTransactionId);
        }
    }

    public void ObserveWrite(
        DbContext context,
        MessageDeliveryObservers observers,
        MessageEnvelope envelope,
        Guid rowId,
        Guid transactionId,
        OutboxTransactionInquiry? inquiry)
    {
        Notifications ??= new OutboxDeliveryNotifications(this);
        Notifications.Written(
            context,
            observers,
            envelope,
            rowId,
            transactionId,
            ExternalTransactionId,
            inquiry);
    }

    /// <summary>
    /// Tracks the storing or cancelling of a scheduled message before its statement runs.
    /// </summary>
    public OutboxDeliveryNotifications.Entry ObserveSchedule(
        DbContext context,
        MessageDeliveryObservers observers,
        TrackedWrite write,
        Guid rowId,
        string token,
        Guid transactionId,
        OutboxTransactionInquiry? inquiry)
    {
        Notifications ??= new OutboxDeliveryNotifications(this);

        return Notifications.BeginSchedule(
            context,
            observers,
            write,
            rowId,
            token,
            transactionId,
            ExternalTransactionId,
            inquiry);
    }

    /// <summary>
    /// Marks the start of a save of the context.
    /// </summary>
    public void BeginSave(DbContext context)
    {
        // Settles the save before this one, which ends it.
        Notifications?.SaveStarted();

        IsSaving = true;
        SaveDatabaseTransactionId = context.Database.CurrentTransaction?.TransactionId;
        _saveTransactionId = null;
        SaveInquiry = null;
    }

    /// <summary>
    /// Marks the end of a save of the context. A save that succeeded leaves no staged outbox messages, and a
    /// save that did not succeed keeps them staged.
    /// </summary>
    /// <param name="succeeded">Whether the save wrote its changes.</param>
    public void EndSave(bool succeeded)
    {
        IsSaving = false;
        _saveTransactionId = null;

        if (succeeded)
        {
            HasStagedMessages = false;
        }
    }

    /// <summary>
    /// Returns the identifier that the outbox messages written by the save in progress share. The first call
    /// in a save resolves it with <see cref="GetTransactionId"/>.
    /// </summary>
    /// <param name="context">The context that is saved.</param>
    /// <param name="candidate">The identifier to use when no transaction is active.</param>
    public Guid GetSaveTransactionId(DbContext context, Guid candidate)
        => _saveTransactionId ??= GetTransactionId(context, candidate);

    /// <summary>
    /// Returns the identifier that the outbox messages written in the current transaction of the context
    /// share. Every context in the same <see cref="Transaction"/> gets the same identifier, and without a
    /// transaction the result is <paramref name="candidate"/>.
    /// </summary>
    /// <param name="context">The context that writes the outbox messages.</param>
    /// <param name="candidate">The identifier to use when no transaction is active.</param>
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
                _systemTransactionId = CreateTransactionId(systemTransaction);
            }

            return _systemTransactionId;
        }

        return candidate;
    }

    private static Guid CreateTransactionId(Transaction transaction)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(MemoryMarshal.AsBytes(transaction.TransactionInformation.LocalIdentifier.AsSpan()), hash);

        return new Guid(hash[..16]);
    }

    public void ResetState()
    {
        Version++;
        Notifications?.Abandon();
        Notifications = null;
        ExternalTransactionId = null;
        HasUncommittedMessages = false;
        HasStagedMessages = false;
        SuppressCommitSignal = false;
        HasUnsignaledCommit = false;
        IsSaving = false;
        SaveDatabaseTransactionId = null;
        SaveInquiry = null;
        _ambientInquiries.Clear();
        _externalInquiry = null;
        _saveTransactionId = null;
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
