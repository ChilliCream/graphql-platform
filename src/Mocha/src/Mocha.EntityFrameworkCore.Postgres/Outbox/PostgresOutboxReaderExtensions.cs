using Microsoft.EntityFrameworkCore;
using Mocha.EntityFrameworkCore.Postgres;
using Npgsql;

namespace Mocha.Outbox;

public static class PostgresOutboxReaderExtensions
{
    public static async Task<IReadOnlyList<PersistedOutboxMessage>> ReadOutboxMessagesAsync(
        this DbContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var table = new OutboxTableInfo();
        OutboxServiceCollectionExtensions.ConfigureOutboxTableInfo(table, context.Model);

        var database = context.Database;
        var connection = (NpgsqlConnection)database.GetDbConnection();
        var messages = new List<PersistedOutboxMessage>();

        await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = PostgresMessageOutboxQueries.From(table).ReadEvents;

                var reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        messages.Add(
                            new PersistedOutboxMessage(
                                reader.GetGuid(0),
                                PostgresOutboxEnvelope.Read(reader, 1),
                                reader.GetInt32(2),
                                reader.IsDBNull(3) ? null : reader.GetGuid(3)));
                    }
                }
            }
        }
        finally
        {
            await database.CloseConnectionAsync().ConfigureAwait(false);
        }

        return messages;
    }
}
