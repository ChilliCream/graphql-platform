using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Mocha.EntityFrameworkCore;
using Mocha.Middlewares;
using Mocha.Utils;

namespace Mocha.Outbox;

/// <summary>
/// Stages message envelopes as <see cref="OutboxMessage"/> entities of its context. The documents of the staged
/// envelopes are released when the context is disposed or returned to its pool.
/// </summary>
internal sealed class PostgresDbContextOutbox(ICurrentDbContext currentContext)
    : IDbContextOutboxSink, IResettableService, IDisposable
{
    private TimeProvider? _timeProvider;
    private PooledArrayWriter? _arrayWriter;
    private Utf8JsonWriter? _jsonWriter;
    private List<JsonDocument>? _documents;

    public EntityEntry Stage(MessageEnvelope envelope, out Guid rowId)
    {
        var context = currentContext.Context;
        _timeProvider ??= context.GetMessagingServices().TimeProvider;
        _arrayWriter ??= new PooledArrayWriter();
        _jsonWriter ??= new Utf8JsonWriter(_arrayWriter);
        JsonDocument? document = null;

        try
        {
            var writer = new MessageEnvelopeWriter(_jsonWriter);
            writer.WriteMessage(envelope);
            _jsonWriter.Flush();
            var reader = new Utf8JsonReader(_arrayWriter.WrittenMemory.Span);
            document = JsonDocument.ParseValue(ref reader);
            var message = new OutboxMessage(
                OutboxMessageIdGenerator.Next(),
                document,
                _timeProvider.GetUtcNow().UtcDateTime)
            {
                // A scheduled message is handed to the scheduler and is not ordered by key.
                OrderingKey = envelope.ScheduledTime is null
                    ? envelope.Headers?.Get(MessageHeaders.OrderingKey)
                    : null
            };
            var state = context.GetService<DbContextOutboxState>();

            if (state.IsSaving)
            {
                message.TransactionId = state.GetSaveTransactionId(context, message.Id);
            }

            var entry = Add(context, message);
            (_documents ??= []).Add(document);
            document = null;
            rowId = message.Id;

            return entry;
        }
        finally
        {
            document?.Dispose();
            _jsonWriter.Reset();
            _arrayWriter.Reset();
        }
    }

    public void ResetState()
    {
        if (_documents is null)
        {
            return;
        }

        foreach (var document in _documents)
        {
            document.Dispose();
        }

        _documents.Clear();
    }

    public Task ResetStateAsync(CancellationToken cancellationToken = default)
    {
        ResetState();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        ResetState();
        _jsonWriter?.Dispose();
        _arrayWriter?.Dispose();
    }

    private static EntityEntry<OutboxMessage> Add(DbContext context, OutboxMessage message)
    {
        try
        {
            return context.Add(message);
        }
        catch (Exception ex) when (context.Model.FindEntityType(typeof(OutboxMessage)) is null)
        {
            throw ThrowHelper.OutboxMessageNotInModel(context.GetType(), ex);
        }
        catch
        {
            context.Entry(message).State = EntityState.Detached;
            throw;
        }
    }
}
