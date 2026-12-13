using CookieCrumble.Resources;
using Testcontainers.PostgreSql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlResource _resource = new Resource();

    public async ValueTask InitializeAsync()
    {
        await _resource.InitializeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _resource.DisposeAsync();
    }

    public async Task<string> CreateDatabaseAsync()
    {
        var dbName = $"test_{Guid.NewGuid():N}";
        await _resource.CreateDatabaseAsync(dbName);
        return _resource.GetConnectionString(dbName);
    }

    private sealed class Resource : PostgreSqlResource
    {
        protected override PostgreSqlBuilder Configure(PostgreSqlBuilder builder)
            => builder.WithCommand("-c", "max_connections=500");
    }
}
