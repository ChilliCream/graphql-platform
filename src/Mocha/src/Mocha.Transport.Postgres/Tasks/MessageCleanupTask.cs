using Microsoft.Extensions.Logging;

namespace Mocha.Transport.Postgres.Tasks;

/// <summary>
/// A background task that periodically deletes expired messages that have not been
/// picked up by a consumer. Runs every 60 seconds.
/// </summary>
internal sealed class MessageCleanupTask(
    PostgresConnectionManager connectionManager,
    IReadOnlyPostgresSchemaOptions schemaOptions,
    ILogger logger,
    PostgresDroppedMessageReporter? reporter)
    : PostgresBackgroundTask(connectionManager, schemaOptions, logger)
{
    /// <inheritdoc />
    protected override TimeSpan Interval => TimeSpan.FromSeconds(60);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var connection = await ConnectionManager.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText = PostgresDroppedMessageReporter.Returning(
            reporter,
            SchemaOptions,
            $"""
            DELETE FROM {SchemaOptions.MessageTable}
            WHERE expiration_time IS NOT NULL
              AND expiration_time < now()
              AND consumer_id IS NULL
            """);

        var deleted = await PostgresDroppedMessageReporter
            .ExecuteAsync(reporter, command, ct)
            .ConfigureAwait(false);

        if (deleted > 0)
        {
            Logger.ExpiredMessagesCleanup(deleted);
        }
    }
}

internal static partial class Logs
{
    [LoggerMessage(LogLevel.Information, "Message cleanup removed {DeletedCount} expired messages.")]
    public static partial void ExpiredMessagesCleanup(this ILogger logger, int deletedCount);
}
