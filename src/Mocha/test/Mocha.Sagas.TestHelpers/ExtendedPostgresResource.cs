using CookieCrumble.Resources;
using Npgsql;

namespace Mocha.Sagas.Tests;

/// <summary>
/// PostgreSQL test resource with schema inspection helpers.
/// </summary>
public sealed class ExtendedPostgresResource : IAsyncLifetime
{
    private readonly PostgreSqlResource _resource = new();

    public async ValueTask InitializeAsync()
    {
        await _resource.InitializeAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _resource.DisposeAsync().ConfigureAwait(false);
    }

    public async Task CreateDatabaseAsync(string dbName)
    {
        await _resource.CreateDatabaseAsync(dbName).ConfigureAwait(false);
    }

    public string GetConnectionString(string dbName)
    {
        return _resource.GetConnectionString(dbName);
    }

    public async Task<string> FetchSchemaAsync(string dbName)
    {
        var connectionString = GetConnectionString(dbName);
        var connection = new NpgsqlConnection(connectionString);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        await connection.OpenAsync().ConfigureAwait(false);

        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);
        command.CommandText =
            """
            SELECT table_name, column_name, data_type, is_nullable
            FROM information_schema.columns
            WHERE table_schema = 'public'
            ORDER BY table_name, ordinal_position
            """;

        var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        await using var readerDisposal = reader.ConfigureAwait(false);
        var schema = new System.Text.StringBuilder();

        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            schema.AppendLine(
                $"{reader["table_name"]}.{reader["column_name"]}: {reader["data_type"]} ({reader["is_nullable"]})");
        }

        return schema.ToString();
    }
}
