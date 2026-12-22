using CookieCrumble.Resources;

namespace Mocha.Transport.Kafka.Tests.Helpers;

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlResource _resource = new();

    public async ValueTask InitializeAsync() => await _resource.InitializeAsync();

    public async ValueTask DisposeAsync() => await _resource.DisposeAsync();

    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"test_{Guid.NewGuid():N}";
        await _resource.CreateDatabaseAsync(name);
        return _resource.GetConnectionString(name);
    }
}
