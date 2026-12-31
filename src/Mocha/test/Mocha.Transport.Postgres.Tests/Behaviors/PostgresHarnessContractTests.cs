using Microsoft.Extensions.DependencyInjection;
using Mocha.Testing;
using Mocha.Transport.Postgres.Tests.Helpers;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class PostgresHarnessContractTests(PostgresFixture fixture) : HarnessContractTests
{
    protected override Type TransportType => typeof(PostgresMessagingTransport);

    protected override async Task<HarnessHost> CreateHostAsync(
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure)
    {
        var db = await fixture.CreateDatabaseAsync($"harness_{Guid.NewGuid():N}");
        var builder = new ServiceCollection().AddMessageBusTestHarness().AddMessageBus();
        configure(builder);
        builder.AddPostgres(
            t =>
            {
                t.ConnectionString(db.ConnectionString);
                PostgresTransportContractTests.Configure(t, topology);
            });

        return new HarnessHost(builder.Services.BuildServiceProvider(), db.DisposeAsync);
    }
}
