#if !NITRO
using System.Text.Json;
#endif
using HotChocolate.Execution;
#if !NITRO
using HotChocolate.Fusion.Execution;
using HotChocolate.Fusion.Packaging;
#endif
using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;
#if !NITRO
using Microsoft.Extensions.Logging;
#endif

namespace HotChocolate.Fusion.Configuration;

public sealed class ConnectorRefusalTests : FusionTestBase
{
#if !NITRO
    private const string ConnectorMessage =
        "The source schema 'catalog' uses HTTP connectors, which require Nitro Router. "
        + "This gateway cannot execute the configuration.";

    private const string HttpSchema = """
        enum fusion__Schema {
          CATALOG_ITEMS @fusion__schema_metadata(
            name: "catalog_items_0", kind: "Http", origin: "catalog", coordinate: "Query.items#0")
        }
        type Query {
          items: [ID] @fusion__field(schema: CATALOG_ITEMS)
            @fusion__http(schema: CATALOG_ITEMS, method: "GET", route: "/items", selection: "ids")
        }
        """;

    private const string MapSchema = """
        enum fusion__Schema {
          CATALOG_ITEMS @fusion__schema_metadata(
            name: "catalog_items_0", kind: "Map", origin: "catalog", coordinate: "Query.items#0")
        }
        type Query {
          items: [ID] @fusion__field(schema: CATALOG_ITEMS)
            @fusion__map(schema: CATALOG_ITEMS, selection: "ids")
        }
        """;

    [Theory]
    [InlineData(HttpSchema)]
    [InlineData(MapSchema)]
    public async Task Load_Should_Fail_When_ConfigurationContainsConnectors(string schema)
    {
        // arrange
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var directory = Directory.CreateTempSubdirectory();
        var fileName = System.IO.Path.Combine(directory.FullName, "gateway.far");

        try
        {
            using (var archive = FusionArchive.Create(fileName))
            {
                var version = WellKnownVersions.ConnectorGatewayFormatVersion;
                using var settings = JsonDocument.Parse("{}");
                await archive.SetArchiveMetadataAsync(
                    new ArchiveMetadata { SourceSchemas = ["catalog"], SupportedGatewayFormats = [version] },
                    timeout.Token);
                await archive.SetGatewayConfigurationAsync(schema, settings, version, timeout.Token);
                await archive.CommitAsync(timeout.Token);
            }

            await using var provider = new FileSystemFusionConfigurationProvider(fileName);
            await using var services = new ServiceCollection()
                .AddGraphQLGateway()
                .AddConfigurationProvider(_ => provider)
                .Services
                .BuildServiceProvider();
            var manager = services.GetRequiredService<IRequestExecutorProvider>();

            // act
            var error = await Assert.ThrowsAsync<UnsupportedGatewayConfigurationException>(
                () => manager.GetExecutorAsync(cancellationToken: timeout.Token).AsTask());

            // assert
            Assert.Equal(ConnectorMessage, error.Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Reload_Should_KeepPreviousExecutor_When_NewConfigurationContainsConnectors()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var logger = new ReloadLogger();
        var provider = new TestFusionConfigurationProvider(CreateFusionConfiguration("type Query { ready: Boolean }"));
        await using var services = new ServiceCollection()
            .AddSingleton<ILogger<FusionRequestExecutorManager>>(logger)
            .AddGraphQLGateway()
            .AddConfigurationProvider(_ => provider)
            .Services
            .BuildServiceProvider();
        var manager = services.GetRequiredService<IRequestExecutorProvider>();
        var initialExecutor = await manager.GetExecutorAsync(cancellationToken: ct);
        await using var connectorProvider = new InMemoryFusionConfigurationProvider(
            Utf8GraphQLParser.Parse(HttpSchema), null);

        // act
        provider.UpdateConfiguration(connectorProvider.Configuration);
        var logged = await logger.Message.WaitAsync(TimeSpan.FromSeconds(10), ct);
        var currentExecutor = await manager.GetExecutorAsync(cancellationToken: ct);

        // assert
        Assert.Equal((LogLevel.Error, ConnectorMessage), logged);
        Assert.Same(initialExecutor, currentExecutor);
    }

    [Theory]
    [InlineData("id->lower()")]
    [InlineData("items->filter(i => i.id)")]
    [InlineData("id ?? name")]
    [InlineData("{ value: $(1) }")]
    [InlineData("items[{ value: $context.tenant }]")]
    public async Task Load_Should_Fail_When_RequirementUsesRouterMapping(string map)
    {
        // arrange
        await using var services = CreateServicesWithRequirement(map);
        var manager = services.GetRequiredService<IRequestExecutorProvider>();

        // act
        var error = await Assert.ThrowsAsync<UnsupportedGatewayConfigurationException>(
            () => manager.GetExecutorAsync(cancellationToken: TestContext.Current.CancellationToken).AsTask());

        // assert
        Assert.Equal(
            "The requirement on 'Query.label' in source schema 'catalog' uses mapping functions or the router context, "
            + "which require Nitro Router. This gateway cannot execute the configuration.",
            error.Message);
    }

    [Theory]
    [InlineData("", "@fusion__inaccessible")]
    [InlineData("@fusion__inaccessible", "")]
    public async Task Load_Should_Fail_When_InaccessibleMemberUsesRouterMapping(
        string typeDirective,
        string fieldDirective)
    {
        // arrange
        await using var services = new ServiceCollection()
            .AddGraphQLGateway()
            .AddInMemoryConfiguration(Utf8GraphQLParser.Parse(
                $$"""
                enum fusion__Schema { CATALOG @fusion__schema_metadata(name: "catalog") }
                type Query { ready: Boolean @fusion__field(schema: CATALOG) }
                type Item {{typeDirective}} {
                  id: ID @fusion__field(schema: CATALOG)
                  label: String {{fieldDirective}} @fusion__field(schema: CATALOG)
                    @fusion__requires(schema: CATALOG, field: "label(input: String): String", map: ["$context.tenant"])
                }
                """))
            .Services
            .BuildServiceProvider();
        var manager = services.GetRequiredService<IRequestExecutorProvider>();

        // act
        var error = await Assert.ThrowsAsync<UnsupportedGatewayConfigurationException>(
            () => manager.GetExecutorAsync(cancellationToken: TestContext.Current.CancellationToken).AsTask());

        // assert
        Assert.Equal(
            "The requirement on 'Item.label' in source schema 'catalog' uses mapping functions or the router context, "
            + "which require Nitro Router. This gateway cannot execute the configuration.",
            error.Message);
    }
#endif

    [Theory]
    [InlineData("id")]
    [InlineData("$tenant.id")]
    public async Task Load_Should_Succeed_When_RequirementUsesSupportedMapping(string map)
    {
        // arrange
        await using var services = CreateServicesWithRequirement(map);
        var manager = services.GetRequiredService<IRequestExecutorProvider>();

        // act
        var executor = await manager.GetExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.True(executor.Schema.QueryType.Fields.ContainsName("label"));
    }

    [Fact]
    public async Task Load_Should_FailWithSchemaTypeError_When_SchemaEnumIsMissing()
    {
        // arrange
        await using var services = new ServiceCollection()
            .AddGraphQLGateway()
            .AddInMemoryConfiguration(Utf8GraphQLParser.Parse("type Query { ready: Boolean }"))
            .Services
            .BuildServiceProvider();
        var manager = services.GetRequiredService<IRequestExecutorProvider>();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.GetExecutorAsync(cancellationToken: TestContext.Current.CancellationToken).AsTask());

        // assert
        Assert.Equal("An executable schema must specify the 'fusion__Schema' type.", error.Message);
    }

    private static ServiceProvider CreateServicesWithRequirement(string map)
        => new ServiceCollection()
            .AddGraphQLGateway()
            .AddInMemoryConfiguration(Utf8GraphQLParser.Parse(
                $$"""
                enum fusion__Schema { CATALOG @fusion__schema_metadata(name: "catalog") }
                type Query {
                  id: ID @fusion__field(schema: CATALOG)
                  name: String @fusion__field(schema: CATALOG)
                  items: [Item] @fusion__field(schema: CATALOG)
                  label: String @fusion__field(schema: CATALOG)
                    @fusion__requires(schema: CATALOG, field: "label(input: String): String", map: ["{{map}}"])
                }
                type Item { id: ID @fusion__field(schema: CATALOG) }
                """))
            .Services
            .BuildServiceProvider();

#if !NITRO
    private sealed class ReloadLogger : ILogger<FusionRequestExecutorManager>
    {
        private readonly TaskCompletionSource<(LogLevel Level, string Text)> _message =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<(LogLevel Level, string Text)> Message => _message.Task;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Error;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                _message.TrySetResult((logLevel, formatter(state, exception)));
            }
        }
    }
#endif
}
