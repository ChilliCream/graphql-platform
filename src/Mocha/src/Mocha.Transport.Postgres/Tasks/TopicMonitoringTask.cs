using Microsoft.Extensions.Logging;

namespace Mocha.Transport.Postgres.Tasks;

/// <summary>
/// A background task that periodically queries and logs topic statistics including
/// the number of subscriptions per topic. Runs every 5 minutes.
/// </summary>
internal sealed class TopicMonitoringTask(
    PostgresConnectionManager connectionManager,
    IReadOnlyPostgresSchemaOptions schemaOptions,
    ILogger logger)
    : PostgresBackgroundTask(connectionManager, schemaOptions, logger)
{
    /// <inheritdoc />
    protected override TimeSpan Interval => TimeSpan.FromMinutes(5);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var naming = SchemaOptions;
        var connection = await ConnectionManager.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);

        command.CommandText =
            $"""
            SELECT t.id, t.name, COUNT(s.id) AS subscription_count
            FROM {naming.TopicTable} t
            LEFT JOIN {naming.QueueSubscriptionTable} s ON s.source_id = t.id
            GROUP BY t.id, t.name;
            """;

        var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using var readerDisposal = reader.ConfigureAwait(false);

        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var topicId = reader.GetInt64(0);
            var topicName = reader.GetString(1);
            var subscriptionCount = reader.GetInt64(2);

            Logger.TopicStatistics(topicName, topicId, subscriptionCount);
        }
    }
}

internal static partial class Logs
{
    [LoggerMessage(LogLevel.Information, "Topic {TopicName} (id={TopicId}): {SubscriptionCount} subscriptions.")]
    public static partial void TopicStatistics(this ILogger logger, string topicName, long topicId, long subscriptionCount);
}
