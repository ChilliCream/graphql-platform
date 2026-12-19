using System.Text;
using Mocha.Middlewares;
using Npgsql;

namespace Mocha.Transport.Postgres.Tasks;

internal sealed class PostgresDroppedMessageReporter(
    PostgresMessagingTransport transport,
    MessageDeliveryObservers observers)
{
    private static readonly string s_messageIdHeader =
        Encoding.UTF8.GetString(PostgresMessageHeaders.MessageId);

    public static string Returning(
        PostgresDroppedMessageReporter? reporter,
        IReadOnlyPostgresSchemaOptions schemaOptions,
        string delete)
    {
        if (reporter is null)
        {
            return delete;
        }

        return $"""
            WITH deleted AS (
                {delete}
                RETURNING queue_id, consumer_id, headers ->> '{s_messageIdHeader}' AS message_id
            )
            SELECT d.message_id, q.name::text, d.consumer_id IS NOT NULL
            FROM deleted d
            JOIN {schemaOptions.QueueTable} q ON q.id = d.queue_id;
            """;
    }

    public static async Task<int> ExecuteAsync(
        PostgresDroppedMessageReporter? reporter,
        NpgsqlCommand command,
        CancellationToken cancellationToken)
    {
        if (reporter is null)
        {
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var dropped = new List<(string? MessageId, string Queue, bool Leased)>();
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var messageId = reader.IsDBNull(0) ? null : reader.GetString(0);
                dropped.Add((messageId, reader.GetString(1), reader.GetBoolean(2)));
            }
        }

        foreach (var (messageId, queue, leased) in dropped)
        {
            reporter.Report(messageId, queue, leased);
        }

        return dropped.Count;
    }

    private void Report(string? messageId, string queueName, bool leased)
    {
        if (messageId is null || leased || !transport.ReportsEnqueued(queueName))
        {
            return;
        }

        observers.Report(
            new(
                MessageDeliveryKind.Discarded,
                Envelope: new MessageEnvelope { MessageId = messageId },
                Address: transport.GetQueueAddress(queueName)));
    }
}
