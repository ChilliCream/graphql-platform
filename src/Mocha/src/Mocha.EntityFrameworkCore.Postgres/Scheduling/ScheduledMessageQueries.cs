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
    /// Gets or sets the SQL query that returns the seconds until the earliest pending message is due. The
    /// result is not positive when a message is due, and null when no message is pending.
    /// </summary>
    public string NextWakeInterval { get; set; } = null!;

    /// <summary>
    /// Gets or sets the SQL statement that locks a single scheduled message row for processing,
    /// increments the times-sent counter, and returns the ID and envelope.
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
                INSERT INTO {t.QualifiedTableName} ("{t.Id}", "{t.Envelope}", "{t.ScheduledTime}", "{t.TimesSent}", "{t.MaxAttempts}", "{t.CreatedAt}")
                VALUES (@id, @envelope, @scheduled_time, 0, 10, NOW());
                """,

            NextWakeInterval = $"""
                SELECT (EXTRACT(EPOCH FROM MIN("{t.ScheduledTime}")) - EXTRACT(EPOCH FROM NOW()))::double precision
                    AS "SecondsUntilDue"
                FROM {t.QualifiedTableName};
                """,

            ProcessMessage = $"""
                UPDATE {t.QualifiedTableName}
                SET "{t.TimesSent}" = "{t.TimesSent}" + 1,
                    "{t.ScheduledTime}" = NOW() + INTERVAL '{RetryDelaySeconds} seconds'
                WHERE "{t.Id}" = (
                    SELECT "{t.Id}" FROM {t.QualifiedTableName}
                    WHERE "{t.ScheduledTime}" <= NOW()
                    ORDER BY "{t.ScheduledTime}"
                    FOR UPDATE SKIP LOCKED
                    LIMIT 1
                )
                RETURNING
                    "{t.Id}",
                    "{t.Envelope}",
                    "{t.TimesSent}";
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
