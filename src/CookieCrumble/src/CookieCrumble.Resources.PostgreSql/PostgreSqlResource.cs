using Npgsql;
using Testcontainers.PostgreSql;

namespace CookieCrumble.Resources;

public class PostgreSqlResource : ContainerResource<PostgreSqlContainer>
{
    public string ConnectionString => Container.GetConnectionString();

    public async Task CreateDatabaseAsync(string name)
    {
        var connection = GetConnection();
        await using var connectionDisposal = connection.ConfigureAwait(false);
        await connection.OpenAsync().ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);
        var quotedName = new NpgsqlCommandBuilder().QuoteIdentifier(name);
        command.CommandText = $"CREATE DATABASE {quotedName};";
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    public NpgsqlConnection GetConnection(string? database = null)
        => new(database is null ? ConnectionString : GetConnectionString(database));

    public string GetConnectionString(string database)
        => new NpgsqlConnectionStringBuilder(ConnectionString) { Database = database }
            .ConnectionString;

    public async Task RunSqlScriptAsync(string sql, string database)
    {
        var connection = GetConnection(database);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        await connection.OpenAsync().ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);

        // The synchronous overload is the only one present in every Npgsql version consumers load.
        connection.ReloadTypes();
    }

    protected override PostgreSqlContainer Build()
        => Configure(new PostgreSqlBuilder("postgres:15.1")).Build();

    protected virtual PostgreSqlBuilder Configure(PostgreSqlBuilder builder) => builder;
}
