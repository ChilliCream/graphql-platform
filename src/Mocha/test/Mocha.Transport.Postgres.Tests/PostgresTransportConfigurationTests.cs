using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Transport.Postgres.Tests;

public class PostgresTransportConfigurationTests
{
    [Fact]
    public async Task AddPostgres_Should_UseApplicationServices_When_ConfiguringRuntime()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus()
            .Host((sp, host) => host.ServiceName(sp.GetRequiredService<Settings>().Name))
            .AddPostgres((sp, transport) =>
                transport.ConnectionString(sp.GetRequiredService<Settings>().ConnectionString));
        services.AddSingleton(new Settings("orders", "Host=localhost;Database=orders"));
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Equal("orders", runtime.Host.ServiceName);
        Assert.IsType<PostgresMessagingTransport>(Assert.Single(runtime.Transports));
    }

    [Fact]
    public void DefaultName_Should_BePostgres()
    {
        Assert.Equal("postgres", PostgresTransportConfiguration.DefaultName);
    }

    [Fact]
    public void DefaultSchema_Should_BePostgres()
    {
        Assert.Equal("postgres", PostgresTransportConfiguration.DefaultSchema);
    }

    [Fact]
    public void Constructor_Should_SetDefaults_When_Created()
    {
        // act
        var config = new PostgresTransportConfiguration();

        // assert
        Assert.Equal("postgres", config.Name);
        Assert.Equal("postgres", config.Schema);
        Assert.Equal("localhost", config.Host);
        Assert.Equal(5432, config.Port);
        Assert.Null(config.ConnectionString);
        Assert.Empty(config.Topics);
        Assert.Empty(config.Queues);
        Assert.Empty(config.Subscriptions);
    }

    [Fact]
    public void ConnectionString_Should_BeSettable()
    {
        // arrange
        var config = new PostgresTransportConfiguration();

        // act
        config.ConnectionString = "Host=myhost;Database=mydb";

        // assert
        Assert.Equal("Host=myhost;Database=mydb", config.ConnectionString);
    }

    [Fact]
    public void Host_Should_BeSettable()
    {
        // arrange
        var config = new PostgresTransportConfiguration();

        // act
        config.Host = "myhost.example.com";

        // assert
        Assert.Equal("myhost.example.com", config.Host);
    }

    [Fact]
    public void Port_Should_BeSettable()
    {
        // arrange
        var config = new PostgresTransportConfiguration();

        // act
        config.Port = 5433;

        // assert
        Assert.Equal(5433, config.Port);
    }

    private sealed record Settings(string Name, string ConnectionString);
}
