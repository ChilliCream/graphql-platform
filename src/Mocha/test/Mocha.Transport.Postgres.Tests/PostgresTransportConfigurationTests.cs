using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Transport.Postgres.Tests;

public sealed class PostgresTransportConfigurationTests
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
    public async Task AddPostgres_Should_RunCallbackAfterHostCallbacks_When_RegisteredBeforeThem()
    {
        // arrange
        var calls = new List<string>();
        var services = new ServiceCollection();
        services.AddMessageBus()
            .AddPostgres((_, transport) =>
            {
                calls.Add("transport");
                transport.ConnectionString(ConnectionString);
            })
            .Host((_, _) => calls.Add("host with services"))
            .Host(_ => calls.Add("host"));
        await using var provider = services.BuildServiceProvider();

        // act
        provider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Equal(["host with services", "host", "transport"], calls);
    }

    [Fact]
    public async Task AddPostgres_Should_NotRunCallback_Until_RuntimeIsResolved()
    {
        // arrange
        var calls = 0;
        var services = new ServiceCollection();
        services.AddMessageBus()
            .AddPostgres((_, transport) =>
            {
                calls++;
                transport.ConnectionString(ConnectionString);
            });
        await using var provider = services.BuildServiceProvider();
        var callsBeforeResolve = calls;

        // act
        provider.GetRequiredService<IMessagingRuntime>();
        provider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Equal(0, callsBeforeResolve);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AddPostgres_Should_ApplyDefaultsBeforeCallback_When_ConfiguredWithServices()
    {
        // arrange
        var withServices = new ServiceCollection();
        withServices.AddMessageBus()
            .AddEventHandler<OrderPlacedHandler>()
            .AddPostgres((_, transport) => transport.ConnectionString(ConnectionString));
        var withoutServices = new ServiceCollection();
        withoutServices.AddMessageBus()
            .AddEventHandler<OrderPlacedHandler>()
            .AddPostgres(transport => transport.ConnectionString(ConnectionString));
        await using var first = withServices.BuildServiceProvider();
        await using var second = withoutServices.BuildServiceProvider();

        // act
        var actual = GetEndpointNames(first.GetRequiredService<IMessagingRuntime>());
        var expected = GetEndpointNames(second.GetRequiredService<IMessagingRuntime>());

        // assert
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task AddPostgres_Should_PassRootProvider_When_RuntimeIsResolvedFromScope()
    {
        // arrange
        IServiceProvider? captured = null;
        var services = new ServiceCollection();
        services.AddMessageBus()
            .AddPostgres((sp, transport) =>
            {
                captured = sp;
                transport.ConnectionString(ConnectionString);
            });
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();

        // act
        scope.ServiceProvider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Same(provider.GetRequiredService<IServiceProvider>(), captured);
        Assert.NotSame(scope.ServiceProvider, captured);
    }

    [Fact]
    public async Task AddPostgres_Should_Throw_When_CallbackResolvesScopedServiceAndScopesAreValidated()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddScoped<Tenant>();
        services.AddMessageBus()
            .AddPostgres((sp, transport) =>
                transport.ConnectionString(sp.GetRequiredService<Tenant>().ConnectionString));
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            scope.ServiceProvider.GetRequiredService<IMessagingRuntime>);

        // assert
        Assert.Equal(
            $"Cannot resolve scoped service '{typeof(Tenant).FullName}' from root provider.",
            exception.Message);
    }

    [Fact]
    public async Task AddPostgres_Should_ResolveScopedServiceFromRoot_When_ScopesAreNotValidated()
    {
        // arrange
        Tenant? captured = null;
        var services = new ServiceCollection();
        services.AddScoped<Tenant>();
        services.AddMessageBus()
            .AddPostgres((sp, transport) =>
            {
                captured = sp.GetRequiredService<Tenant>();
                transport.ConnectionString(captured.ConnectionString);
            });
        await using var provider = services.BuildServiceProvider(validateScopes: false);
        await using var scope = provider.CreateAsyncScope();

        // act
        scope.ServiceProvider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Same(provider.GetRequiredService<Tenant>(), captured);
        Assert.NotSame(scope.ServiceProvider.GetRequiredService<Tenant>(), captured);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddPostgres_Should_AddOneTransportPerCall_When_CalledTwice(bool secondWithServices)
    {
        // arrange
        var calls = new List<string>();
        var services = new ServiceCollection();
        var builder = services.AddMessageBus()
            .AddEventHandler<OrderPlacedHandler>()
            .AddPostgres((_, transport) =>
            {
                calls.Add("first");
                transport.ConnectionString(ConnectionString);
            });
        if (secondWithServices)
        {
            builder.AddPostgres((_, transport) =>
            {
                calls.Add("second");
                transport.ConnectionString(ConnectionString);
            });
        }
        else
        {
            builder.AddPostgres(transport =>
            {
                calls.Add("second");
                transport.ConnectionString(ConnectionString);
            });
        }

        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Equal(["first", "second"], calls);
        Assert.Equal(["postgres", "postgres"], runtime.Transports.Select(t => t.Name));
        Assert.Equal(
            [2, 1],
            runtime.Transports.Select(t => t.ReceiveEndpoints.Count));
        Assert.Contains(
            runtime.Transports[0].ReceiveEndpoints,
            e => e.Kind == ReceiveEndpointKind.Default);
        Assert.Equal(
            ReceiveEndpointKind.Reply,
            Assert.Single(runtime.Transports[1].ReceiveEndpoints).Kind);
    }

    [Fact]
    public void AddPostgres_Should_Throw_When_CallbackWithServicesIsNull()
    {
        // arrange
        var builder = new ServiceCollection().AddMessageBus();

        // act
        var exception = Assert.Throws<ArgumentNullException>(
            () => builder.AddPostgres((Action<IServiceProvider, IPostgresMessagingTransportDescriptor>)null!));

        // assert
        Assert.Equal("configure", exception.ParamName);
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

    private const string ConnectionString = "Host=localhost;Database=orders";

    private static string[] GetEndpointNames(IMessagingRuntime runtime)
        => Assert.Single(runtime.Transports)
            .ReceiveEndpoints.Select(e => e.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private sealed record Settings(string Name, string ConnectionString);

    private sealed class Tenant
    {
        public string ConnectionString { get; } = PostgresTransportConfigurationTests.ConnectionString;
    }

    public sealed record OrderPlaced(string OrderId);

    public sealed class OrderPlacedHandler : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken) => default;
    }
}
