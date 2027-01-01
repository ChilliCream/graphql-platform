using Mocha.EntityFrameworkCore.Postgres;
using Npgsql;
using NpgsqlTypes;

namespace Mocha.Outbox;

/// <summary>
/// Holds pre-built SQL query strings for Postgres outbox operations, generated from
/// <see cref="OutboxTableInfo"/> column and table metadata.
/// The parameter <c>@now</c> is the current time of the host.
/// </summary>
internal sealed class PostgresMessageOutboxQueries
{
    /// <summary>
    /// The number of seconds a message waits before it is dispatched again after a failed attempt.
    /// </summary>
    public const int RetryDelaySeconds = 10;

    /// <summary>
    /// The maximum number of messages of one transaction that are dispatched in one batch.
    /// </summary>
    public const int BatchSize = 100;

    /// <summary>
    /// Gets or sets the SQL statement to insert a new message envelope into the outbox table.
    /// </summary>
    public string InsertEnvelope { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL query that returns the earliest due time of the first messages of the
    /// pending transactions. A first message that waits for its ordering key is not considered.
    /// The result is null when no message is pending.
    /// </summary>
    public string NextDueTime { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL statement that locks the first message of one due transaction, counts an attempt
    /// for it, and returns up to <see cref="BatchSize"/> messages of that transaction in identifier order. The
    /// last two columns tell whether the message has an ordering key and whether it waits for an older message
    /// of another transaction with that key. A first message that waits is not locked.
    /// </summary>
    public string ProcessEvent { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL statement that locks the first message of the transaction <c>@TransactionId</c> when
    /// it has not been attempted yet and does not wait for its ordering key, counts an attempt for it, and returns
    /// the same columns as <see cref="ProcessEvent"/>.
    /// </summary>
    public string ProcessTransactionEvent { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL query that returns whether the transaction <c>@TransactionId</c> has a pending
    /// message with an ordering key.
    /// </summary>
    public string HasOrderedTransactionEvents { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL statement to delete a processed outbox message by its identifier.
    /// </summary>
    public string DeleteEvent { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL statement that deletes the messages of a transaction up to a message identifier.
    /// </summary>
    public string DeleteTransactionEvents { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL statement that stores the attempt count of a failed message and makes the message
    /// due at <c>@DueTime</c>.
    /// </summary>
    public string RescheduleEvent { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL statement that deletes every message. It locks the messages in
    /// identifier order before it deletes, so it waits for a message that is being sent and cannot
    /// deadlock.
    /// </summary>
    public string DeleteAllEvents { get; set; } = null!;

    public string ReadEvents { get; set; } = null!;

    /// <summary>
    /// Creates a new <see cref="PostgresMessageOutboxQueries"/> instance with SQL queries built from the provided table metadata.
    /// </summary>
    /// <param name="t">The outbox table info containing column and table names.</param>
    /// <returns>A fully initialized <see cref="PostgresMessageOutboxQueries"/> instance.</returns>
    public static PostgresMessageOutboxQueries From(OutboxTableInfo t)
    {
        var table = t.QualifiedTableName;

        var recordAttempt = $"""
            "{t.TimesSent}" = "{t.TimesSent}" + 1,
            "{t.CreatedAt}" = @now + INTERVAL '{RetryDelaySeconds} seconds'
            """;

        // A row is the first of its transaction when no row with the same transaction ID has a smaller ID.
        var isFirstOfTransaction = $"""
            (m."{t.TransactionId}" IS NULL OR NOT EXISTS (
                SELECT 1 FROM {table} e
                WHERE e."{t.TransactionId}" = m."{t.TransactionId}" AND e."{t.Id}" < m."{t.Id}"))
            """;

        // The first message is locked only when it does not wait, the messages after it are checked one by one.
        var batch = $"""
            SELECT m."{t.Id}", m."{t.Envelope}", h."{t.TransactionId}", h."{t.TimesSent}",
                m."{t.OrderingKey}" IS NOT NULL, FALSE
            FROM head h
            JOIN {table} m ON m."{t.Id}" = h."{t.Id}"
            UNION ALL
            SELECT r."{t.Id}", r."{t.Envelope}", h."{t.TransactionId}", r."{t.TimesSent}" + 1,
                r."{t.OrderingKey}" IS NOT NULL, NOT {IsNextOfOrderingKey("r")}
            FROM head h
            CROSS JOIN LATERAL (
                SELECT m."{t.Id}", m."{t.Envelope}", m."{t.TransactionId}", m."{t.TimesSent}",
                    m."{t.OrderingKey}", m."{t.SequenceNumber}"
                FROM {table} m
                WHERE m."{t.TransactionId}" = h."{t.TransactionId}" AND m."{t.Id}" > h."{t.Id}"
                ORDER BY m."{t.Id}"
                LIMIT {BatchSize - 1}
            ) r
            ORDER BY 1;
            """;

        return new PostgresMessageOutboxQueries
        {
            InsertEnvelope = $"""
                INSERT INTO {table} (
                    "{t.Id}", "{t.Envelope}", "{t.TimesSent}", "{t.CreatedAt}", "{t.TransactionId}", "{t.OrderingKey}")
                VALUES (@id, @envelope, 0, @now, @transactionId, @orderingKey);
                """,

            NextDueTime = $"""
                SELECT MIN(m."{t.CreatedAt}")
                FROM {table} m
                WHERE {isFirstOfTransaction} AND {IsNextOfOrderingKey("m")};
                """,

            ProcessEvent = $"""
                WITH head AS (
                    UPDATE {table}
                    SET {recordAttempt}
                    WHERE "{t.Id}" = (
                        SELECT m."{t.Id}" FROM {table} m
                        WHERE (m."{t.TimesSent}" = 0 OR m."{t.CreatedAt}" <= @now) AND {isFirstOfTransaction}
                            AND {IsNextOfOrderingKey("m")}
                        ORDER BY m."{t.CreatedAt}", m."{t.Id}"
                        FOR UPDATE OF m SKIP LOCKED
                        LIMIT 1
                    )
                    RETURNING "{t.Id}", "{t.TransactionId}", "{t.TimesSent}"
                )
                {batch}
                """,

            ProcessTransactionEvent = $"""
                WITH head AS (
                    UPDATE {table}
                    SET {recordAttempt}
                    WHERE "{t.Id}" = (
                        SELECT m."{t.Id}" FROM {table} m
                        WHERE m."{t.TransactionId}" = @TransactionId AND m."{t.TimesSent}" = 0
                            AND {isFirstOfTransaction}
                            AND {IsNextOfOrderingKey("m")}
                        FOR UPDATE OF m SKIP LOCKED
                        LIMIT 1
                    )
                    RETURNING "{t.Id}", "{t.TransactionId}", "{t.TimesSent}"
                )
                {batch}
                """,

            HasOrderedTransactionEvents = $"""
                SELECT EXISTS (
                    SELECT 1 FROM {table}
                    WHERE "{t.TransactionId}" = @TransactionId AND "{t.OrderingKey}" IS NOT NULL);
                """,

            DeleteEvent = $"""
                DELETE FROM {table}
                WHERE "{t.Id}" = @EventId;
                """,

            DeleteTransactionEvents = $"""
                DELETE FROM {table}
                WHERE "{t.TransactionId}" = @TransactionId AND "{t.Id}" <= @LastEventId;
                """,

            RescheduleEvent = $"""
                UPDATE {table}
                SET "{t.TimesSent}" = @TimesSent,
                    "{t.CreatedAt}" = @DueTime
                WHERE "{t.Id}" = @EventId;
                """,

            // A sender locks the first message of a transaction, which has the smallest identifier.
            DeleteAllEvents = $"""
                DELETE FROM {table}
                WHERE "{t.Id}" IN (SELECT "{t.Id}" FROM {table} ORDER BY "{t.Id}" FOR UPDATE);
                """,

            ReadEvents = $"""
                SELECT "{t.Id}", "{t.Envelope}", "{t.TimesSent}", "{t.TransactionId}"
                FROM {table}
                ORDER BY "{t.Id}";
                """
        };

        // A row waits when another transaction has a row with the same ordering key and a smaller sequence
        // number. The other row is ignored when a later row of the own transaction was inserted before it:
        // that row could be what the other transaction waits for, and both would wait forever. The null check
        // keeps the planner from rewriting the condition to a join, which compares all rows of a key.
        string IsNextOfOrderingKey(string row) => $"""
            ({row}."{t.OrderingKey}" IS NULL OR NOT EXISTS (
                SELECT 1 FROM {table} o
                WHERE o."{t.OrderingKey}" = {row}."{t.OrderingKey}"
                    AND o."{t.SequenceNumber}" < {row}."{t.SequenceNumber}"
                    AND o."{t.TransactionId}" IS DISTINCT FROM {row}."{t.TransactionId}"
                    AND NOT EXISTS (
                        SELECT 1 FROM {table} l
                        WHERE l."{t.TransactionId}" = {row}."{t.TransactionId}"
                            AND l."{t.Id}" > {row}."{t.Id}"
                            AND l."{t.SequenceNumber}" < o."{t.SequenceNumber}")))
            """;
    }
}

/// <summary>
/// Adds the time parameters of the outbox statements.
/// </summary>
internal static class PostgresOutboxParameterExtensions
{
    /// <summary>
    /// Adds a <c>timestamp with time zone</c> parameter that holds <paramref name="time"/> in UTC,
    /// cut to whole microseconds.
    /// </summary>
    public static void AddTimestamp(
        this NpgsqlParameterCollection parameters,
        string name,
        DateTimeOffset time)
    {
        // PostgreSQL stores whole microseconds. A due time rounded up is not due at that time.
        var ticks = time.UtcTicks - (time.UtcTicks % TimeSpan.TicksPerMicrosecond);

        parameters.Add(
            new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
            {
                Value = new DateTimeOffset(ticks, TimeSpan.Zero)
            });
    }
}
