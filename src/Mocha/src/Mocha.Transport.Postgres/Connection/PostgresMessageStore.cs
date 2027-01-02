using System.Data;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Mocha.Transport.Postgres;

/// <summary>
/// Provides database operations for storing and retrieving messages from PostgreSQL.
/// Handles message dispatch (publish/send) and receive (read/delete/release) operations.
/// </summary>
public sealed class PostgresMessageStore
{
    private static readonly string s_messageIdHeader =
        Encoding.UTF8.GetString(PostgresMessageHeaders.MessageId);

    private readonly PostgresConnectionManager _connectionManager;
    private readonly IReadOnlyPostgresSchemaOptions _schemaOptions;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Creates a message store. The clock of <paramref name="timeProvider"/> decides when a
    /// scheduled message is due and when a message has expired.
    /// </summary>
    public PostgresMessageStore(
        PostgresConnectionManager connectionManager,
        IReadOnlyPostgresSchemaOptions schemaOptions,
        TimeProvider timeProvider)
    {
        _connectionManager = connectionManager;
        _schemaOptions = schemaOptions;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Publishes a message to all queues subscribed to the specified topic.
    /// Uses a single INSERT...SELECT to fan out the message and NOTIFY to signal receivers.
    /// </summary>
    public Task PublishAsync(
        ReadOnlyMemory<byte> body,
        ReadOnlyMemory<byte> headers,
        string topicName,
        DateTimeOffset? scheduledTime,
        CancellationToken cancellationToken)
        => PublishAsync(body, headers, topicName, scheduledTime, copies: null, cancellationToken);

    internal async Task PublishAsync(
        ReadOnlyMemory<byte> body,
        ReadOnlyMemory<byte> headers,
        string topicName,
        DateTimeOffset? scheduledTime,
        List<PostgresMessageCopy>? copies,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = $"""
            WITH inserted_messages AS (
                INSERT INTO {_schemaOptions.MessageTable} (body, headers, scheduled_time, queue_id)
                SELECT @body, @headers, @scheduled_time, qs.destination_id
                FROM {_schemaOptions.QueueSubscriptionTable} qs
                INNER JOIN {_schemaOptions.TopicTable} t ON qs.source_id = t.id
                WHERE t.name = @topic_name
                RETURNING transport_message_id, queue_id
            )
            SELECT inserted_messages.transport_message_id, {QueueNameColumn(copies)}pg_notify(
                '{_schemaOptions.NotificationChannel}',
                q.name::text
            )
            FROM inserted_messages
            JOIN {_schemaOptions.QueueTable} q ON inserted_messages.queue_id = q.id;
            """;

        command.Parameters.Add(new NpgsqlParameter("body", NpgsqlDbType.Bytea) { Value = body });
        command.Parameters.Add(
            new NpgsqlParameter("headers", NpgsqlDbType.Jsonb) { Value = !headers.IsEmpty ? headers : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("topic_name", NpgsqlDbType.Text) { Value = topicName });
        AddTimestamp(command, "scheduled_time", scheduledTime);

        await ExecuteInsertAsync(command, copies, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a message directly to a specific queue.
    /// </summary>
    public Task SendAsync(
        ReadOnlyMemory<byte> body,
        ReadOnlyMemory<byte> headers,
        string queueName,
        DateTimeOffset? scheduledTime,
        CancellationToken cancellationToken)
        => SendAsync(body, headers, queueName, scheduledTime, copies: null, cancellationToken);

    internal async Task SendAsync(
        ReadOnlyMemory<byte> body,
        ReadOnlyMemory<byte> headers,
        string queueName,
        DateTimeOffset? scheduledTime,
        List<PostgresMessageCopy>? copies,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = $"""
            WITH queue_info AS (
                SELECT id FROM {_schemaOptions.QueueTable} WHERE name = @queue_name LIMIT 1
            ),
            inserted_message AS (
                INSERT INTO {_schemaOptions.MessageTable} (body, headers, scheduled_time, queue_id)
                SELECT @body, @headers, @scheduled_time, queue_info.id
                FROM queue_info
                RETURNING transport_message_id, queue_id
            )
            SELECT inserted_message.transport_message_id, {QueueNameColumn(copies)}pg_notify(
                '{_schemaOptions.NotificationChannel}',
                q.name::text
            )
            FROM inserted_message
            JOIN {_schemaOptions.QueueTable} q ON inserted_message.queue_id = q.id;
            """;

        command.Parameters.Add(new NpgsqlParameter("body", NpgsqlDbType.Bytea) { Value = body });
        command.Parameters.Add(
            new NpgsqlParameter("headers", NpgsqlDbType.Jsonb) { Value = !headers.IsEmpty ? headers : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("queue_name", NpgsqlDbType.Text) { Value = queueName });
        AddTimestamp(command, "scheduled_time", scheduledTime);

        await ExecuteInsertAsync(command, copies, cancellationToken).ConfigureAwait(false);
    }

    private static void AddRunningIds(NpgsqlCommand command, Guid[] runningIds)
        => command.Parameters.Add(
            new NpgsqlParameter("running_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
            {
                Value = runningIds
            });

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset? time)
    {
        object value = DBNull.Value;

        if (time is { } instant)
        {
            // PostgreSQL stores whole microseconds. A due time rounded up is not due at that time.
            var ticks = instant.UtcTicks - (instant.UtcTicks % TimeSpan.TicksPerMicrosecond);
            value = new DateTimeOffset(ticks, TimeSpan.Zero);
        }

        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value });
    }

    private static string QueueNameColumn(List<PostgresMessageCopy>? copies)
        => copies is null ? "" : "q.name::text, ";

    private static async Task ExecuteInsertAsync(
        NpgsqlCommand command,
        List<PostgresMessageCopy>? copies,
        CancellationToken cancellationToken)
    {
        if (copies is null)
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using var readerDisposal = reader.ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            copies.Add(new PostgresMessageCopy(reader.GetGuid(0), reader.GetString(1)));
        }
    }

    /// <summary>
    /// Publishes a scheduled message to all queues subscribed to the specified topic and returns
    /// the inserted transport message identifiers.
    /// </summary>
    public Task<IReadOnlyList<Guid>> PublishScheduledAsync(
        ReadOnlyMemory<byte> body,
        ReadOnlyMemory<byte> headers,
        string topicName,
        DateTimeOffset scheduledTime,
        CancellationToken cancellationToken)
        => PublishScheduledAsync(
            body,
            headers,
            topicName,
            scheduledTime,
            copies: null,
            cancellationToken);

    internal async Task<IReadOnlyList<Guid>> PublishScheduledAsync(
        ReadOnlyMemory<byte> body,
        ReadOnlyMemory<byte> headers,
        string topicName,
        DateTimeOffset scheduledTime,
        List<PostgresMessageCopy>? copies,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = $"""
            WITH inserted_messages AS (
                INSERT INTO {_schemaOptions.MessageTable} (body, headers, scheduled_time, queue_id)
                SELECT @body, @headers, @scheduled_time, qs.destination_id
                FROM {_schemaOptions.QueueSubscriptionTable} qs
                INNER JOIN {_schemaOptions.TopicTable} t ON qs.source_id = t.id
                WHERE t.name = @topic_name
                RETURNING transport_message_id, queue_id
            )
            SELECT inserted_messages.transport_message_id,
                   {QueueNameColumn(copies)}pg_notify(
                       '{_schemaOptions.NotificationChannel}',
                       q.name::text)
            FROM inserted_messages
            JOIN {_schemaOptions.QueueTable} q ON inserted_messages.queue_id = q.id;
            """;

        command.Parameters.Add(new NpgsqlParameter("body", NpgsqlDbType.Bytea) { Value = body });
        command.Parameters.Add(
            new NpgsqlParameter("headers", NpgsqlDbType.Jsonb) { Value = !headers.IsEmpty ? headers : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("topic_name", NpgsqlDbType.Text) { Value = topicName });
        AddTimestamp(command, "scheduled_time", scheduledTime);

        var ids = new List<Guid>();
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using var readerDisposal = reader.ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = reader.GetGuid(0);
            ids.Add(id);
            copies?.Add(new PostgresMessageCopy(id, reader.GetString(1)));
        }

        return ids;
    }

    /// <summary>
    /// Sends a scheduled message directly to a specific queue and returns the inserted transport
    /// message identifier.
    /// </summary>
    public Task<Guid> SendScheduledAsync(
        ReadOnlyMemory<byte> body,
        ReadOnlyMemory<byte> headers,
        string queueName,
        DateTimeOffset scheduledTime,
        CancellationToken cancellationToken)
        => SendScheduledAsync(
            body,
            headers,
            queueName,
            scheduledTime,
            copies: null,
            cancellationToken);

    internal async Task<Guid> SendScheduledAsync(
        ReadOnlyMemory<byte> body,
        ReadOnlyMemory<byte> headers,
        string queueName,
        DateTimeOffset scheduledTime,
        List<PostgresMessageCopy>? copies,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = $"""
            WITH queue_info AS (
                SELECT id FROM {_schemaOptions.QueueTable} WHERE name = @queue_name LIMIT 1
            ),
            inserted_message AS (
                INSERT INTO {_schemaOptions.MessageTable} (body, headers, scheduled_time, queue_id)
                SELECT @body, @headers, @scheduled_time, queue_info.id
                FROM queue_info
                RETURNING transport_message_id, queue_id
            )
            SELECT inserted_message.transport_message_id,
                   pg_notify('{_schemaOptions.NotificationChannel}', q.name::text)
            FROM inserted_message
            JOIN {_schemaOptions.QueueTable} q ON inserted_message.queue_id = q.id;
            """;

        command.Parameters.Add(new NpgsqlParameter("body", NpgsqlDbType.Bytea) { Value = body });
        command.Parameters.Add(
            new NpgsqlParameter("headers", NpgsqlDbType.Jsonb) { Value = !headers.IsEmpty ? headers : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("queue_name", NpgsqlDbType.Text) { Value = queueName });
        AddTimestamp(command, "scheduled_time", scheduledTime);

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (result is Guid id)
        {
            copies?.Add(new PostgresMessageCopy(id, queueName));
            return id;
        }

        throw new InvalidOperationException($"Postgres queue '{queueName}' was not found.");
    }

    /// <summary>
    /// Cancels scheduled transport messages that have not yet been delivered.
    /// </summary>
    public async Task<bool> CancelScheduledMessagesAsync(
        IReadOnlyCollection<Guid> transportMessageIds,
        CancellationToken cancellationToken)
    {
        if (transportMessageIds.Count == 0)
        {
            return false;
        }

        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = $"""
            DELETE FROM {_schemaOptions.MessageTable}
            WHERE transport_message_id = ANY(@ids)
              AND scheduled_time IS NOT NULL
              AND consumer_id IS NULL
              AND last_delivered IS NULL
            RETURNING transport_message_id;
            """;

        command.Parameters.Add(
            new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
            {
                Value = transportMessageIds.ToArray()
            });

        var cancelled = false;
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using var readerDisposal = reader.ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            cancelled = true;
        }

        return cancelled;
    }

    /// <summary>
    /// Reads and locks a batch of messages from the specified queue for processing.
    /// Uses SELECT ... FOR UPDATE SKIP LOCKED to support concurrent consumers.
    /// Messages that have reached their max delivery count are not returned. The delivery that
    /// reaches it has the <see cref="PostgresMessageItem.ExceededMaxDelivery"/> flag set.
    /// </summary>
    public Task<PostgresMessageBatch> ReadMessagesAsync(
        int count,
        string queueName,
        Guid consumerId,
        CancellationToken cancellationToken)
        => ReadMessagesAsync(count, queueName, consumerId, runningIds: [], cancellationToken);

    /// <summary>
    /// Reads and locks a batch like the public overload, and leaves out the messages that the
    /// caller is still running.
    /// </summary>
    internal async Task<PostgresMessageBatch> ReadMessagesAsync(
        int count,
        string queueName,
        Guid consumerId,
        Guid[] runningIds,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var transaction = await connection
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var transactionDisposal = transaction.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = $"""
            WITH eligible_messages AS (
                SELECT m.*
                FROM {_schemaOptions.MessageTable} m
                INNER JOIN {_schemaOptions.QueueTable} q ON m.queue_id = q.id
                WHERE q.name = @queue_name
                  AND m.consumer_id IS NULL
                  AND m.transport_message_id <> ALL(@running_ids)
                  AND m.delivery_count < m.max_delivery_count
                  AND (m.expiration_time IS NULL OR m.expiration_time > @now)
                  AND (m.scheduled_time IS NULL OR m.scheduled_time <= @now)
                  AND (m.last_delivered IS NULL
                    OR m.last_delivered + (INTERVAL '1 second' * power(2, LEAST(m.delivery_count, 10))) <= now())
                FOR UPDATE SKIP LOCKED
                LIMIT @count
            ),
            updated_messages AS (
                UPDATE {_schemaOptions.MessageTable}
                SET consumer_id = @consumer_id,
                    last_delivered = now(),
                    delivery_count = {_schemaOptions.MessageTable}.delivery_count + 1
                FROM eligible_messages em
                WHERE {_schemaOptions.MessageTable}.transport_message_id = em.transport_message_id
                RETURNING
                    {_schemaOptions.MessageTable}.transport_message_id,
                    {_schemaOptions.MessageTable}.body,
                    {_schemaOptions.MessageTable}.headers,
                    {_schemaOptions.MessageTable}.queue_id,
                    {_schemaOptions.MessageTable}.sent_time,
                    {_schemaOptions.MessageTable}.delivery_count,
                    {_schemaOptions.MessageTable}.max_delivery_count,
                    {_schemaOptions.MessageTable}.error_reason
            )
            SELECT
                um.transport_message_id,
                um.body,
                um.headers,
                um.queue_id,
                um.sent_time,
                um.delivery_count,
                um.max_delivery_count,
                um.error_reason
            FROM updated_messages um
            """;

        command.Parameters.Add(new NpgsqlParameter("queue_name", NpgsqlDbType.Text) { Value = queueName });
        command.Parameters.Add(new NpgsqlParameter("consumer_id", NpgsqlDbType.Uuid) { Value = consumerId });
        command.Parameters.Add(new NpgsqlParameter("count", NpgsqlDbType.Integer) { Value = count });
        AddRunningIds(command, runningIds);
        AddTimestamp(command, "now", _timeProvider.GetUtcNow());

        var batch = new PostgresMessageBatch();
        var reader = await command
            .ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken)
            .ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var transportMessageId = reader.GetGuid(0);
                var body = await ReadBytesAsync(batch, reader, 1, cancellationToken)
                    .ConfigureAwait(false);
                var headers = await ReadBytesAsync(batch, reader, 2, cancellationToken)
                    .ConfigureAwait(false);
                var queueId = reader.GetInt64(3);
                var sentTime = reader.GetDateTime(4);
                var deliveryCount = reader.GetInt32(5);
                var maxDeliveryCount = reader.GetInt32(6);
                var errorReason = reader.IsDBNull(7) ? null : reader.GetString(7);

                batch.Messages.Add(
                    new PostgresMessageItem(
                        transportMessageId,
                        body,
                        headers,
                        queueId,
                        sentTime,
                        deliveryCount,
                        maxDeliveryCount,
                        errorReason,
                        ExceededMaxDelivery: deliveryCount >= maxDeliveryCount));
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return batch;
    }

    private static async Task<ReadOnlyMemory<byte>> ReadBytesAsync(
        PostgresMessageBatch batch,
        NpgsqlDataReader reader,
        int ordinal,
        CancellationToken cancellationToken)
    {
        if (reader.IsDBNull(ordinal))
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        var bytes = await reader
            .GetFieldValueAsync<ReadOnlyMemory<byte>>(ordinal, cancellationToken)
            .ConfigureAwait(false);

        if (bytes.Length == 0)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        var memory = batch.GetMemory(bytes.Length);
        bytes.CopyTo(memory);
        return memory;
    }

    /// <summary>
    /// Deletes a message after successful processing.
    /// </summary>
    public Task DeleteMessageAsync(Guid transportMessageId, CancellationToken cancellationToken)
        => TryDeleteMessageAsync(transportMessageId, cancellationToken);

    /// <summary>
    /// Deletes the message and returns whether this call removed it.
    /// </summary>
    internal async Task<bool> TryDeleteMessageAsync(
        Guid transportMessageId,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = $"DELETE FROM {_schemaOptions.MessageTable} WHERE transport_message_id = @id";
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = transportMessageId });

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>
    /// Deletes every message of the specified queues, whatever its state, and returns the deleted
    /// copies.
    /// </summary>
    internal async Task<IReadOnlyList<PostgresMessageCopy>> DeleteQueueMessagesAsync(
        string[] queueNames,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = $"""
            DELETE FROM {_schemaOptions.MessageTable} m
            USING {_schemaOptions.QueueTable} q
            WHERE m.queue_id = q.id
              AND q.name = ANY(@queue_names)
            RETURNING m.transport_message_id, q.name::text;
            """;
        // Only the token ends the wait for a row that another transaction locks.
        command.CommandTimeout = 0;

        command.Parameters.Add(
            new NpgsqlParameter("queue_names", NpgsqlDbType.Array | NpgsqlDbType.Text)
            {
                Value = queueNames
            });

        var deleted = new List<PostgresMessageCopy>();
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using var readerDisposal = reader.ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            deleted.Add(new PostgresMessageCopy(reader.GetGuid(0), reader.GetString(1)));
        }

        return deleted;
    }

    /// <summary>
    /// Releases a message back to the queue for redelivery after a processing failure.
    /// Optionally records error information from the failed attempt.
    /// </summary>
    public Task ReleaseMessageAsync(
        Guid transportMessageId,
        ErrorInfo? errorInfo,
        CancellationToken cancellationToken)
        => TryReleaseMessageAsync(
            transportMessageId,
            consumerId: null,
            errorInfo,
            cancellationToken);

    /// <summary>
    /// Releases the message and returns whether this call changed it. With a
    /// <paramref name="consumerId"/> the message is released only while that consumer holds it.
    /// </summary>
    internal async Task<bool> TryReleaseMessageAsync(
        Guid transportMessageId,
        Guid? consumerId,
        ErrorInfo? errorInfo,
        CancellationToken cancellationToken)
    {
        if (errorInfo is not null)
        {
            await UpdateErrorReasonAsync(transportMessageId, errorInfo, cancellationToken)
                .ConfigureAwait(false);
        }

        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        var holder = consumerId is null ? "" : "AND consumer_id = @consumer_id";
        command.CommandText = $"""
            WITH updated_message AS (
                UPDATE {_schemaOptions.MessageTable}
                SET consumer_id = NULL
                WHERE transport_message_id = @id {holder}
                RETURNING queue_id
            )
            SELECT q.id, pg_notify(
                '{_schemaOptions.NotificationChannel}',
                q.name::text
            )
            FROM updated_message
            JOIN {_schemaOptions.QueueTable} q ON updated_message.queue_id = q.id;
            """;

        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = transportMessageId });

        if (consumerId is { } holderId)
        {
            command.Parameters.Add(new NpgsqlParameter("consumer_id", NpgsqlDbType.Uuid) { Value = holderId });
        }

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <summary>
    /// Releases a message back to the queue for redelivery after a processing failure.
    /// </summary>
    public Task ReleaseMessageAsync(Guid transportMessageId, CancellationToken cancellationToken)
        => ReleaseMessageAsync(transportMessageId, errorInfo: null, cancellationToken);

    /// <summary>
    /// Releases the messages that are still leased by the specified consumer back to the queue
    /// without counting the interrupted delivery, so they are eligible for delivery immediately.
    /// Messages that were deleted or already released are not affected.
    /// </summary>
    public Task ReleaseLeasedMessagesAsync(
        Guid[] transportMessageIds,
        Guid consumerId,
        CancellationToken cancellationToken)
        => ReleaseLeasedMessagesAndReturnIdsAsync(
            transportMessageIds,
            consumerId,
            cancellationToken);

    internal async Task<IReadOnlyList<Guid>> ReleaseLeasedMessagesAndReturnIdsAsync(
        Guid[] transportMessageIds,
        Guid consumerId,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = $"""
            WITH released AS (
                UPDATE {_schemaOptions.MessageTable}
                SET consumer_id = NULL,
                    last_delivered = NULL,
                    delivery_count = delivery_count - 1
                WHERE transport_message_id = ANY(@ids)
                  AND consumer_id = @consumer_id
                RETURNING transport_message_id, queue_id
            )
            SELECT released.transport_message_id,
                   pg_notify('{_schemaOptions.NotificationChannel}', q.name::text)
            FROM released
            JOIN {_schemaOptions.QueueTable} q ON released.queue_id = q.id;
            """;

        command.Parameters.Add(
            new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = transportMessageIds });
        command.Parameters.Add(new NpgsqlParameter("consumer_id", NpgsqlDbType.Uuid) { Value = consumerId });

        var released = new List<Guid>();
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using var readerDisposal = reader.ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            released.Add(reader.GetGuid(0));
        }

        return released;
    }

    internal async Task<bool> MoveToErrorQueueAsync(
        Guid transportMessageId,
        Guid consumerId,
        string errorQueueName,
        ErrorInfo errorInfo,
        string exceptionType,
        DateTimeOffset faultedAt,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = CreateMoveToErrorQueueSql(
            "m.transport_message_id = @id AND m.consumer_id = @consumer_id",
            "FOR UPDATE OF m");

        var errorEntry = JsonSerializer.Serialize(new[] { errorInfo });

        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = transportMessageId });
        command.Parameters.Add(new NpgsqlParameter("consumer_id", NpgsqlDbType.Uuid) { Value = consumerId });
        command.Parameters.Add(new NpgsqlParameter("error_queue_name", NpgsqlDbType.Text) { Value = errorQueueName });
        command.Parameters.Add(new NpgsqlParameter("error_entry", NpgsqlDbType.Jsonb) { Value = errorEntry });
        command.Parameters.Add(new NpgsqlParameter("exception_type", NpgsqlDbType.Text) { Value = exceptionType });
        command.Parameters.Add(
            new NpgsqlParameter("faulted_at", NpgsqlDbType.Text) { Value = faultedAt.ToString("O") });

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

        return result is Guid;
    }

    internal async Task<IReadOnlyList<PostgresMovedMessage>> MoveExhaustedMessagesAsync(
        int count,
        string queueName,
        string errorQueueName,
        DateTimeOffset faultedAt,
        Guid[] runningIds,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = CreateMoveToErrorQueueSql(
            """
            q.name = @queue_name
            AND m.consumer_id IS NULL
            AND m.transport_message_id <> ALL(@running_ids)
            AND m.delivery_count >= m.max_delivery_count
            """,
            "FOR UPDATE OF m SKIP LOCKED LIMIT @count");

        command.Parameters.Add(new NpgsqlParameter("queue_name", NpgsqlDbType.Text) { Value = queueName });
        command.Parameters.Add(new NpgsqlParameter("count", NpgsqlDbType.Integer) { Value = count });
        AddRunningIds(command, runningIds);
        command.Parameters.Add(new NpgsqlParameter("error_queue_name", NpgsqlDbType.Text) { Value = errorQueueName });
        command.Parameters.Add(new NpgsqlParameter("error_entry", NpgsqlDbType.Jsonb) { Value = DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("exception_type", NpgsqlDbType.Text) { Value = DBNull.Value });
        command.Parameters.Add(
            new NpgsqlParameter("faulted_at", NpgsqlDbType.Text) { Value = faultedAt.ToString("O") });

        var moved = new List<PostgresMovedMessage>();
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using var readerDisposal = reader.ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            // Each column is read into its own memory, so an item stays valid after the read.
            var item = new PostgresMessageItem(
                TransportMessageId: reader.GetGuid(0),
                Body: reader.GetFieldValue<ReadOnlyMemory<byte>>(1),
                Headers: reader.IsDBNull(2)
                    ? ReadOnlyMemory<byte>.Empty
                    : reader.GetFieldValue<ReadOnlyMemory<byte>>(2),
                QueueId: reader.GetInt64(3),
                SentTime: reader.GetDateTime(4),
                DeliveryCount: reader.GetInt32(5),
                MaxDeliveryCount: reader.GetInt32(6),
                ErrorReason: reader.IsDBNull(7) ? null : reader.GetString(7),
                ExceededMaxDelivery: true);
            var lastError = reader.IsDBNull(8) ? null : reader.GetString(8);
            var messageId = reader.IsDBNull(9) ? null : reader.GetString(9);

            moved.Add(new PostgresMovedMessage(item, messageId, lastError));
        }

        return moved;
    }

    private string CreateMoveToErrorQueueSql(string filter, string locking)
        => $"""
            WITH exhausted AS (
                SELECT
                    m.transport_message_id,
                    eq.id AS error_queue_id,
                    m.body,
                    m.headers,
                    m.queue_id,
                    m.sent_time,
                    m.delivery_count,
                    m.max_delivery_count,
                    m.error_reason AS previous_error_reason,
                    COALESCE(m.error_reason, '[]'::jsonb)
                        || COALESCE(@error_entry::jsonb, '[]'::jsonb) AS error_reason
                FROM {_schemaOptions.MessageTable} m
                INNER JOIN {_schemaOptions.QueueTable} q ON m.queue_id = q.id
                INNER JOIN {_schemaOptions.QueueTable} eq ON eq.name = @error_queue_name AND eq.id <> q.id
                WHERE {filter}
                {locking}
            ),
            moved AS (
                UPDATE {_schemaOptions.MessageTable} m
                SET queue_id = e.error_queue_id,
                    consumer_id = NULL,
                    delivery_count = 0,
                    last_delivered = NULL,
                    scheduled_time = NULL,
                    error_reason = NULLIF(e.error_reason, '[]'::jsonb),
                    headers = CASE
                        WHEN e.headers IS NULL OR jsonb_typeof(e.headers) = 'object' THEN
                            COALESCE(e.headers, jsonb_build_object()) || jsonb_strip_nulls(jsonb_build_object(
                                '{MessageHeaders.MessageKind.Key}', '{MessageKind.Fault}',
                                '{MessageHeaders.Fault.ExceptionType.Key}',
                                COALESCE(@exception_type::text, e.error_reason -> -1 ->> 'type'),
                                '{MessageHeaders.Fault.Message.Key}', e.error_reason -> -1 ->> 'message',
                                '{MessageHeaders.Fault.StackTrace.Key}', e.error_reason -> -1 ->> 'stackTrace',
                                '{MessageHeaders.Fault.Timestamp.Key}', @faulted_at::text))
                        ELSE e.headers
                    END
                FROM exhausted e
                WHERE m.transport_message_id = e.transport_message_id
                RETURNING
                    m.transport_message_id,
                    e.body,
                    e.headers,
                    e.queue_id,
                    e.sent_time,
                    e.delivery_count,
                    e.max_delivery_count,
                    e.previous_error_reason,
                    e.error_reason -> -1 AS last_error,
                    m.headers ->> '{s_messageIdHeader}' AS message_id
            )
            SELECT moved.transport_message_id,
                   moved.body,
                   moved.headers,
                   moved.queue_id,
                   moved.sent_time,
                   moved.delivery_count,
                   moved.max_delivery_count,
                   moved.previous_error_reason,
                   moved.last_error,
                   moved.message_id,
                   pg_notify('{_schemaOptions.NotificationChannel}', @error_queue_name)
            FROM moved;
            """;

    /// <summary>
    /// Appends error information to the <c>error_reason</c> JSONB array on a message.
    /// Called when a message processing attempt fails but has not yet exceeded the retry limit.
    /// </summary>
    public async Task UpdateErrorReasonAsync(
        Guid transportMessageId,
        ErrorInfo errorInfo,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = $"""
            UPDATE {_schemaOptions.MessageTable}
            SET error_reason = COALESCE(error_reason, '[]'::jsonb) || @error_entry::jsonb
            WHERE transport_message_id = @id
            """;

        var errorEntry = JsonSerializer.Serialize(new[] { errorInfo });

        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = transportMessageId });
        command.Parameters.Add(new NpgsqlParameter("error_entry", NpgsqlDbType.Jsonb) { Value = errorEntry });

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Queries when the queue has to be read again without a notification: for the next scheduled
    /// message, and for the messages that are due and may wait for their backoff.
    /// </summary>
    internal async Task<PostgresNextWakeUp> GetNextWakeUpAsync(
        string queueName,
        Guid[] runningIds,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = $"""
            SELECT
                min(m.scheduled_time) FILTER (WHERE m.scheduled_time > @now),
                min(GREATEST(
                        m.last_delivered
                            + (INTERVAL '1 second' * power(2, LEAST(m.delivery_count, 10)))
                            - now(),
                        INTERVAL '0'))
                    FILTER (WHERE m.scheduled_time IS NULL OR m.scheduled_time <= @now)
            FROM {_schemaOptions.MessageTable} m
            INNER JOIN {_schemaOptions.QueueTable} q ON m.queue_id = q.id
            WHERE q.name = @queue_name
              AND m.consumer_id IS NULL
              AND m.transport_message_id <> ALL(@running_ids)
              AND m.delivery_count < m.max_delivery_count
              AND (m.expiration_time IS NULL OR m.expiration_time > @now)
              AND (m.scheduled_time IS NOT NULL OR m.last_delivered IS NOT NULL);
            """;

        command.Parameters.Add(new NpgsqlParameter("queue_name", NpgsqlDbType.Text) { Value = queueName });
        AddRunningIds(command, runningIds);
        AddTimestamp(command, "now", _timeProvider.GetUtcNow());

        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using var readerDisposal = reader.ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

        return new PostgresNextWakeUp(
            reader.IsDBNull(0) ? null : new DateTimeOffset(reader.GetDateTime(0), TimeSpan.Zero),
            reader.IsDBNull(1) ? null : reader.GetTimeSpan(1));
    }
}

/// <summary>
/// Represents a message item read from the PostgreSQL message store.
/// </summary>
public sealed record PostgresMessageItem(
    Guid TransportMessageId,
    ReadOnlyMemory<byte> Body,
    ReadOnlyMemory<byte> Headers,
    long QueueId,
    DateTime SentTime,
    int DeliveryCount,
    int MaxDeliveryCount,
    string? ErrorReason,
    bool ExceededMaxDelivery = false);

internal readonly record struct PostgresMessageCopy(Guid TransportMessageId, string QueueName);

/// <summary>
/// A message that was moved to an error queue: its row as it was before the move, its message id,
/// and the last entry of its error reason as JSON.
/// </summary>
internal readonly record struct PostgresMovedMessage(
    PostgresMessageItem Item,
    string? MessageId,
    string? LastError);

/// <summary>
/// When a queue has to be read again. <paramref name="ScheduledTime"/> is a time on the clock of the
/// host, <paramref name="Backoff"/> is a wait in real time where zero means at once, and each is
/// null when no message waits for it.
/// </summary>
internal readonly record struct PostgresNextWakeUp(DateTimeOffset? ScheduledTime, TimeSpan? Backoff);
