using Mocha.EntityFrameworkCore.Postgres;

namespace Mocha.Scheduling;

/// <summary>
/// Holds pre-built SQL query strings for Postgres scheduled message operations, generated from
/// <see cref="ScheduledMessageTableInfo"/> column and table metadata.
/// </summary>
internal sealed class ScheduledMessageQueries
{
    /// <summary>
    /// The number of seconds after a failed dispatch before the message is dispatched again.
    /// </summary>
    public const int RetryDelaySeconds = 10;

    /// <summary>
    /// Gets or sets the SQL statement to insert a new scheduled message into the table.
    /// </summary>
    public string InsertMessage { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL query that returns the earliest due time after <c>@now</c>, and the
    /// seconds until the earliest lease of a due message ends. Each is null when there is none.
    /// </summary>
    public string NextWakeUp { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL statement that leases and returns a single message that is due at
    /// <c>@now</c>: one never tried, by due time, else the one whose lease ended first.
    /// </summary>
    public string ProcessMessage { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL statement to delete a dispatched scheduled message by its identifier.
    /// </summary>
    public string DeleteMessage { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL statement to update the last error for a scheduled message.
    /// </summary>
    public string UpdateLastError { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL statement to cancel a scheduled message by deleting it.
    /// </summary>
    public string CancelMessage { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL statement that deletes every scheduled message. It locks the messages
    /// in identifier order before it deletes, and waits for a message that is being dispatched.
    /// </summary>
    public string DeleteAllMessages { get; set; } = null!;

    /// <summary>
    /// Creates a new <see cref="ScheduledMessageQueries"/> instance with SQL queries built from the provided table metadata.
    /// </summary>
    /// <param name="t">The scheduled message table info containing column and table names.</param>
    /// <returns>A fully initialized <see cref="ScheduledMessageQueries"/> instance.</returns>
    public static ScheduledMessageQueries From(ScheduledMessageTableInfo t)
    {
        return new ScheduledMessageQueries
        {
            InsertMessage = $"""
                INSERT INTO {t.QualifiedTableName} (
                    "{t.Id}",
                    "{t.Envelope}",
                    "{t.EndpointAddress}",
                    "{t.ScheduledTime}",
                    "{t.TimesSent}",
                    "{t.MaxAttempts}",
                    "{t.CreatedAt}")
                VALUES (@id, @envelope, @endpoint_address, @scheduled_time, 0, 10, @created_at);
                """,

            // A message is due by the clock of the host and leased by the clock of the database.
            // GREATEST skips a null, so a due message without a lease gives zero. Each value has its
            // own WHERE, so that the index on the due time serves it.
            NextWakeUp = $"""
                SELECT
                    (SELECT MIN("{t.ScheduledTime}") FROM {t.QualifiedTableName}
                    WHERE "{t.ScheduledTime}" > @now),
                    (SELECT MIN(GREATEST(EXTRACT(EPOCH FROM "{t.LeasedUntil}" - NOW()), 0))::double precision
                    FROM {t.QualifiedTableName}
                    WHERE "{t.ScheduledTime}" <= @now);
                """,

            ProcessMessage = $"""
                UPDATE {t.QualifiedTableName}
                SET "{t.TimesSent}" = "{t.TimesSent}" + 1,
                    "{t.LeasedUntil}" = NOW() + INTERVAL '{RetryDelaySeconds} seconds'
                WHERE "{t.Id}" = COALESCE(
                    (SELECT "{t.Id}" FROM {t.QualifiedTableName}
                    WHERE "{t.ScheduledTime}" <= @now AND "{t.LeasedUntil}" IS NULL
                    ORDER BY "{t.ScheduledTime}"
                    FOR UPDATE SKIP LOCKED
                    LIMIT 1),
                    (SELECT "{t.Id}" FROM {t.QualifiedTableName}
                    WHERE "{t.ScheduledTime}" <= @now AND "{t.LeasedUntil}" <= NOW()
                    ORDER BY "{t.LeasedUntil}", "{t.ScheduledTime}"
                    FOR UPDATE SKIP LOCKED
                    LIMIT 1)
                )
                RETURNING
                    "{t.Id}",
                    "{t.Envelope}",
                    "{t.TimesSent}",
                    "{t.EndpointAddress}";
                """,

            DeleteMessage = $"""
                DELETE FROM {t.QualifiedTableName}
                WHERE "{t.Id}" = @id;
                """,

            UpdateLastError = $"""
                UPDATE {t.QualifiedTableName}
                SET "{t.LastError}" = @last_error::jsonb
                WHERE "{t.Id}" = @id;
                """,

            CancelMessage = $"""
                DELETE FROM {t.QualifiedTableName}
                WHERE "{t.Id}" = @id
                RETURNING "{t.Id}";
                """,

            DeleteAllMessages = $"""
                DELETE FROM {t.QualifiedTableName}
                WHERE "{t.Id}" IN (
                    SELECT "{t.Id}" FROM {t.QualifiedTableName} ORDER BY "{t.Id}" FOR UPDATE);
                """
        };
    }
}
