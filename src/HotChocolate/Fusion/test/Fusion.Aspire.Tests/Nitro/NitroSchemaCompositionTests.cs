using Microsoft.Extensions.Logging.Testing;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using HotChocolate.Fusion.Packaging;
using HotChocolate.Transport.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using IOPath = System.IO.Path;

namespace HotChocolate.Fusion.Aspire.Nitro;

/// <summary>
/// Drives the start gate and the recomposition of a gateway that composes against a Fusion
/// configuration of Nitro, with a source schema resource and a Nitro stand-in on loopback ports.
/// </summary>
/// <remarks>
/// The source schema resource serves its schema from a loopback endpoint and reports that it runs,
/// which is what the composition waits for. Aspire only fires the resource ready event that the
/// health wait waits for from its orchestrator, so the harness composes with a wait on the
/// reported resource state, see <c>CompositionHarness.Create</c>.
/// </remarks>
public sealed class NitroSchemaCompositionTests : IAsyncLifetime
{
    private const string Stage = "production";
    private const string GatewayApiId = "QXBpCmdhdGV3YXk";
    private const string SubgraphApiId = "QXBpCnByb2R1Y3Rz";
    private const string ProductsSchema = "type Query { product: String }";
    private static readonly DateTimeOffset s_now = new(2026, 7, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly NitroTestDirectory _directory = new();
    private readonly FakeTimeProvider _timeProvider = new(s_now);
    private readonly HttpClient _httpClient = new();
    private string _productsProjectFile = null!;
    private string _gatewayProjectFile = null!;
    private string _gatewayArchivePath = null!;
    private FakeNitroServer _server = null!;
    private SchemaEndpointServer _productsServer = null!;

    public async ValueTask InitializeAsync()
    {
        _server = await FakeNitroServer.StartAsync();
        _server.GraphQLHandler = _ => CreateEmptyCompositionSettingsResponse();
        _productsServer = await SchemaEndpointServer.StartAsync(
            "/graphql/schema.graphql",
            ProductsSchema);

        var productsDirectory = Directory.CreateDirectory(_directory.GetPath("products"));
        var gatewayDirectory = Directory.CreateDirectory(_directory.GetPath("gateway"));

        _productsProjectFile = IOPath.Combine(productsDirectory.FullName, "products.csproj");
        _gatewayProjectFile = IOPath.Combine(gatewayDirectory.FullName, "gateway.csproj");
        _gatewayArchivePath = IOPath.Combine(gatewayDirectory.FullName, "gateway.far");

        await File.WriteAllTextAsync(_productsProjectFile, "<Project />");
        await File.WriteAllTextAsync(_gatewayProjectFile, "<Project />");
        await File.WriteAllTextAsync(
            IOPath.Combine(productsDirectory.FullName, "schema-settings.json"),
            """
            {
              "name": "products",
              "transports": {
                "http": {
                  "url": "https://products.example.com/graphql",
                  "devUrl": "{{PRODUCTS_DEV_URL}}"
                }
              },
              "environments": {
                "Aspire": {
                  "PRODUCTS_DEV_URL": "http://localhost:5001/graphql"
                },
                "production": {
                  "PRODUCTS_DEV_URL": "https://products.production.example.com/graphql"
                }
              }
            }
            """);
    }

    public async ValueTask DisposeAsync()
    {
        _httpClient.Dispose();
        _directory.Dispose();
        await _productsServer.DisposeAsync();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task WithNitroComposition_Should_LoadSourceSchemaSettings_When_SourceUsesAddDotnetProject()
    {
        // arrange
        var builder = DistributedApplication.CreateBuilder();
        var source = builder.AddDotnetProject("weather-api", _productsProjectFile)
            .WithHttpEndpoint(name: "http")
            .WithGraphQLHttpEndpoint();
        var gateway = builder.AddProject("gateway", _gatewayProjectFile)
            .WithNitroComposition()
            .WithReference(source);
        var model = new DistributedApplicationModel(builder.Resources);
        var harness = CompositionHarness.Create(coordinator: null, waitForRunningState: true);
        source.Resource.AllocateHttpEndpoint(_productsServer.Port);
        await harness.Notifications.PublishUpdateAsync(
            source.Resource,
            snapshot => snapshot with { State = KnownResourceStates.Running });
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway.Resource,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(["/graphql/schema.graphql"], _productsServer.RequestedPaths);
        Assert.Equal("products", await ReadSourceSchemaNamesAsync());
    }

    [Fact]
    public async Task WithNitroComposition_Should_WriteArchiveBesideGateway_When_GatewayUsesAddDotnetProject()
    {
        // arrange
        var builder = DistributedApplication.CreateBuilder();
        var source = builder.AddProject("products", _productsProjectFile)
            .WithHttpEndpoint(name: "http")
            .WithGraphQLHttpEndpoint();
        var gateway = builder.AddDotnetProject("gateway", _gatewayProjectFile)
            .WithNitroComposition()
            .WithReference(source);
        var model = new DistributedApplicationModel(builder.Resources);
        var harness = CompositionHarness.Create(coordinator: null, waitForRunningState: true);
        source.Resource.AllocateHttpEndpoint(_productsServer.Port);
        await harness.Notifications.PublishUpdateAsync(
            source.Resource,
            snapshot => snapshot with { State = KnownResourceStates.Running });
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway.Resource,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        Assert.True(File.Exists(_gatewayArchivePath), $"Expected an archive at '{_gatewayArchivePath}'.");
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_ComposeTheLocalSchemaOntoTheSeed_When_TheGatewaySelectsAnApi()
    {
        // arrange
        // the seed carries an outdated products schema, so the local products schema has to
        // replace it, and it carries two schemas that only exist in Nitro.
        await ServeSeedAsync();
        var harness = CompositionHarness.Create(CreateCoordinator(), waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        (await DescribeArchiveAsync(TestContext.Current.CancellationToken)).MatchInlineSnapshot(
            """
            Source schemas: orders, products, reviews
            products document: type Query { product: String }
            Gateway settings:
            {
              "sourceSchemas": {
                "products": {
                  "transports": {
                    "http": {
                      "url": "<products>/graphql"
                    }
                  }
                },
                "orders": {
                  "transports": {
                    "http": {
                      "url": "https://orders.example.com/graphql"
                    }
                  }
                },
                "reviews": {
                  "transports": {
                    "http": {
                      "url": "https://reviews.dev.example.com/graphql"
                    }
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_ReadTheComposedConfiguration_When_TheSeedHasAConnector()
    {
        // arrange
        var seed = await NitroTestArchive.CreateAsync(
            TestContext.Current.CancellationToken,
            new NitroTestSourceSchema(
                "weather",
                """
                type Query {
                  temperature: String
                    @http(route: "https://weather.example.com/now", selection: "temperature")
                }
                """,
                CreateSettings("weather", "https://weather.example.com/graphql")));
        _server.DownloadHandler = _ => FakeNitroResponse.Archive(seed);
        var harness = CompositionHarness.Create(
            CreateCoordinator(new RecordingSchemaValidator(blockUntilReleased: false)),
            notifier: new NoopValidationNotifier(),
            waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        using var archive = FusionArchive.Open(_gatewayArchivePath);
        var messages = harness.Logger.Collector.GetSnapshot()
            .Select(entry => entry.Message)
            .ToArray();
        Assert.Equal(
            [WellKnownVersions.ConnectorGatewayFormatVersion],
            await archive.GetSupportedGatewayFormatsAsync(TestContext.Current.CancellationToken));
        Assert.EndsWith(
            "Source schemas from Nitro: weather (https://weather.example.com/graphql).",
            Assert.Single(
                messages,
                message => message.Contains("Source schemas from Nitro", StringComparison.Ordinal)));
        Assert.DoesNotContain(
            messages,
            message => message.Contains("could not be captured", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_WriteGatewayFormat2_0_When_NitroHasNoArchiveYet()
    {
        // arrange
        _server.DownloadHandler = _ => FakeNitroResponse.Status(StatusCodes.Status404NotFound);
        _server.GraphQLHandler = request => request.Body.Contains(
            NitroOperationDocuments.ResolveApiNameOperationName,
            StringComparison.Ordinal)
                ? FakeNitroResponse.Json("""{"data":{"node":{"name":"Gateway"}}}""")
                : CreateCompositionSettingsResponse();
        var harness = CompositionHarness.Create(CreateCoordinator(), waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId, disableSchemaValidation: true);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        using var archive = FusionArchive.Open(_gatewayArchivePath);
        using var configuration = await archive.TryGetGatewayConfigurationAsync(
            WellKnownVersions.LatestGatewayFormatVersion,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            [WellKnownVersions.LatestGatewayFormatVersion],
            await archive.GetSupportedGatewayFormatsAsync(TestContext.Current.CancellationToken));
        Assert.Equal(WellKnownVersions.LatestGatewayFormatVersion, configuration?.Version);
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_UseInitialSettings_When_NitroHasNoArchiveYet()
    {
        // arrange
        _server.DownloadHandler = _ => FakeNitroResponse.Status(StatusCodes.Status404NotFound);
        _server.GraphQLHandler = request => request.Body.Contains(
            NitroOperationDocuments.ResolveApiNameOperationName,
            StringComparison.Ordinal)
                ? FakeNitroResponse.Json("""{"data":{"node":{"name":"Gateway"}}}""")
                : CreateCompositionSettingsResponse();
        var harness = CompositionHarness.Create(CreateCoordinator(), waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId, disableSchemaValidation: true);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        using var archive = FusionArchive.Open(_gatewayArchivePath);
        using var settings = await archive.GetCompositionSettingsAsync(
            TestContext.Current.CancellationToken);

        $"""
        Downloads: {GetDownloadCount()}
        Source schemas: {await ReadSourceSchemaNamesAsync()}
        Composition settings:
        {settings?.RootElement}
        """.MatchInlineSnapshot(
            """
            Downloads: 1
            Source schemas: products
            Composition settings:
            {
              "preprocessor": {
                "excludeByTag": [
                  "internal"
                ]
              },
              "merger": {
                "addFusionDefinitions": null,
                "cacheControlMergeBehavior": "Include",
                "defaultListSize": 25,
                "maxFieldCost": null,
                "maxTypeCost": null,
                "enforceCostLimits": null,
                "skipCostAnalyzer": null,
                "maxResponseSize": null,
                "costPlanCacheSize": null,
                "caseBudget": null,
                "caseBudgetExceededBehavior": null,
                "enableGlobalObjectIdentification": false,
                "enumValuesMergeBehavior": "Union",
                "nodeResolution": "Gateway",
                "removeUnreferencedDefinitions": false,
                "tagMergeBehavior": "IncludePrivate"
              },
              "satisfiability": {
                "includeSatisfiabilityPaths": null
              },
              "apolloFederationCompatibility": {
                "allowNonResolvableInterfaceObjects": true,
                "shareableFieldRuntimeTypeRouting": "CommonRuntimeTypes"
              }
            }
            """);
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_MergeNitroSettings_WhenArchiveExists()
    {
        // arrange
        await ServeSeedAsync();
        _server.GraphQLHandler = _ => CreateCompositionSettingsResponse();
        var harness = CompositionHarness.Create(CreateCoordinator(), waitForRunningState: true);
        var builder = DistributedApplication.CreateBuilder();
        var products = builder
            .AddProject("products", _productsProjectFile)
            .WithHttpEndpoint(name: "http")
            .WithGraphQLHttpEndpoint();
        var configuredGateway = builder
            .AddProject("gateway", _gatewayProjectFile)
            .WithNitroComposition(
                new GraphQLCompositionSettings
                {
                    DisableSchemaValidation = true,
                    EnableGlobalObjectIdentification = true
                })
            .WithNitroApiId(GatewayApiId)
            .WithReference(products);
        var model = new DistributedApplicationModel(builder.Resources);
        var gateway = configuredGateway.Resource;
        products.Resource.AllocateHttpEndpoint(_productsServer.Port);
        await harness.Notifications.PublishUpdateAsync(
            products.Resource,
            snapshot => snapshot with { State = KnownResourceStates.Running });
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        using var archive = FusionArchive.Open(_gatewayArchivePath);
        using var settings = await archive.GetCompositionSettingsAsync(
            TestContext.Current.CancellationToken);

        Assert.NotNull(settings);
        var merger = settings.RootElement.GetProperty("merger");
        var compatibility = settings.RootElement.GetProperty("apolloFederationCompatibility");
        $"""
        Global object identification: {merger.GetProperty("enableGlobalObjectIdentification")}
        Cache control: {merger.GetProperty("cacheControlMergeBehavior")}
        Tag: {merger.GetProperty("tagMergeBehavior")}
        Default list size: {merger.GetProperty("defaultListSize")}
        Enum values: {merger.GetProperty("enumValuesMergeBehavior")}
        Non-resolvable interface objects: {compatibility.GetProperty("allowNonResolvableInterfaceObjects")}
        Shareable field routing: {compatibility.GetProperty("shareableFieldRuntimeTypeRouting")}
        Settings requests: {_server.Requests.Count(
            request => request.Body.Contains(
                NitroOperationDocuments.GetCompositionSettingsOperationName,
                StringComparison.Ordinal))}
        """.MatchInlineSnapshot(
            """
            Global object identification: True
            Cache control: Include
            Tag: IncludePrivate
            Default list size: 25
            Enum values: Union
            Non-resolvable interface objects: True
            Shareable field routing: CommonRuntimeTypes
            Settings requests: 1
            """);
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_DropSchemas_When_TheyAreOnlyInThePreviousOutput()
    {
        // arrange
        // a schema that was composed into the previous output but is neither in the seed nor in
        // the distributed application has to disappear.
        await ServeSeedAsync();
        await File.WriteAllBytesAsync(
            _gatewayArchivePath,
            await NitroTestArchive.CreateAsync(
                TestContext.Current.CancellationToken,
                new NitroTestSourceSchema(
                    "legacy",
                    "type Query { legacy: String }",
                    CreateSettings("legacy", "https://legacy.example.com/graphql"))),
            TestContext.Current.CancellationToken);
        var harness = CompositionHarness.Create(CreateCoordinator(), waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            ["orders", "products", "reviews"],
            await NitroTestArchive.ReadSourceSchemaNamesAsync(
                _gatewayArchivePath,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_NotContactNitro_When_TheGatewaySelectsNoApi()
    {
        // arrange
        await ServeSeedAsync();
        var harness = CompositionHarness.Create(CreateCoordinator(), waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, gatewayApiId: null);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        $"""
        Requests: {_server.Requests.Count}
        Source schemas: {await ReadSourceSchemaNamesAsync()}
        """.MatchInlineSnapshot(
            """
            Requests: 0
            Source schemas: products
            """);
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_ComposeFromTheCache_When_TheDownloadFails()
    {
        // arrange
        await PrimeTheCacheAsync();
        _server.DownloadHandler = _ =>
            FakeNitroResponse.Status(StatusCodes.Status503ServiceUnavailable);
        var harness = CompositionHarness.Create(CreateCoordinator(), waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        $"""
        Source schemas: {await ReadSourceSchemaNamesAsync()}
        Warnings:
        {DescribeWarnings(harness)}
        """.MatchInlineSnapshot(
            """
            Source schemas: orders, products, reviews
            Warnings:
            Attempt 1 of 1 to download the Fusion configuration for the API QXBpCmdhdGV3YXk and the stage production from https://nitro.test/api/v1/apis/QXBpCmdhdGV3YXk/fusion/configurations/latest/download?stage=production&format=far&fusionVersion=2.1.0 failed. Nitro returned the status code 503.
            A fresh Fusion configuration could NOT be fetched from Nitro. The Fusion configuration for the API 'QXBpCmdhdGV3YXk' and the stage 'production' could not be downloaded from 'https://nitro.test/' after 1 attempts (Nitro returned the status code 503.). Falling back to the Fusion configuration that was downloaded at 2026-07-29 12:00:00Z, which may be out of date.
            The source schema 'orders' does not specify a 'devUrl' for its HTTP transport. The composed configuration uses its 'url', which might not be reachable from the local development environment.
            gateway composed against a Fusion configuration that could NOT be refreshed. The configuration of the Nitro API QXBpCmdhdGV3YXk for the stage production was downloaded at 2026-07-29 12:00:00Z and may be out of date, run 'nitro login' when the sign-in expired. Source schemas from Nitro: orders (https://orders.example.com/graphql), reviews (https://reviews.dev.example.com/graphql).
            """);
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_FailTheGateway_When_NeitherNitroNorTheCacheHasAConfiguration()
    {
        // arrange
        _server.DownloadHandler = _ =>
            FakeNitroResponse.Status(StatusCodes.Status503ServiceUnavailable);
        var notifier = new RecordingCompositionNotifier();
        var harness = CompositionHarness.Create(
            CreateCoordinator(),
            compositionNotifier: notifier,
            waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        var exception = await Assert.ThrowsAsync<DistributedApplicationException>(
            () => harness.Composition.ComposeOnGatewayStartAsync(
                gateway,
                model,
                compositionGate,
                TestContext.Current.CancellationToken));

        // assert
        $"""
        Exception: {Normalize(exception.Message)}
        StopApplication calls: {harness.Lifetime.StopApplicationCalls}
        Gate count: {compositionGate.CurrentCount}
        Archive written: {File.Exists(_gatewayArchivePath)}
        Notifications: {string.Join(" | ", notifier.Messages)}
        """.MatchInlineSnapshot(
            """
            Exception: The GraphQL schema composition for 'gateway' failed: The Fusion configuration for the API 'QXBpCmdhdGV3YXk' and the stage 'production' could not be downloaded from 'https://nitro.test/' after 1 attempts (Nitro returned the status code 503.).
            StopApplication calls: 0
            Gate count: 1
            Archive written: False
            Notifications: gateway: Schema composition failed for 'gateway' against stage 'production'; check the logs for details.
            """);
    }

    [Fact]
    public async Task RunGuardedRecompositionAsync_Should_ReuseTheConfigurationOfTheRun_When_ASourceRestarts()
    {
        // arrange
        await ServeSeedAsync();
        var harness = CompositionHarness.Create(CreateCoordinator(), waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // act
        await harness.Composition.RunGuardedRecompositionAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        $"""
        Downloads: {GetDownloadCount()}
        Source schemas: {await ReadSourceSchemaNamesAsync()}
        """.MatchInlineSnapshot(
            """
            Downloads: 1
            Source schemas: orders, products, reviews
            """);
    }

    [Fact]
    public async Task RunGuardedRecompositionAsync_Should_DoNothing_When_TheGatewayHasNoConfigurationOfTheRun()
    {
        // arrange
        // the start gate failed, so no Fusion configuration was acquired for the gateway.
        var notifier = new RecordingCompositionNotifier();
        var harness = CompositionHarness.Create(
            CreateCoordinator(),
            compositionNotifier: notifier,
            waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.RunGuardedRecompositionAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        $"""
        Requests: {_server.Requests.Count}
        Archive written: {File.Exists(_gatewayArchivePath)}
        Notifications: {string.Join(" | ", notifier.Messages)}
        Information:
        {DescribeEntries(harness, LogLevel.Information)}
        """.MatchInlineSnapshot(
            """
            Requests: 0
            Archive written: False
            Notifications: gateway: Schema composition failed for 'gateway' against stage 'production'; check the logs for details.
            Information:
            Skipping the schema recomposition for gateway because no Fusion configuration was acquired for it in this run.
            """);
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_ComposeFromTheCache_When_TheSessionExpired()
    {
        // arrange
        await PrimeTheCacheAsync();
        WriteExpiredSession();
        var harness = CompositionHarness.Create(CreateCoordinator(new TestNitroEnvironment()), waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);
        var requestsBeforeTheStartGate = _server.Requests.Count;

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        $"""
        Requests during the start gate: {_server.Requests.Count - requestsBeforeTheStartGate}
        Source schemas: {await ReadSourceSchemaNamesAsync()}
        Fallback warning: {Normalize(GetFallbackWarning(harness))}
        """.MatchInlineSnapshot(
            """
            Requests during the start gate: 0
            Source schemas: orders, products, reviews
            Fallback warning: A fresh Fusion configuration could NOT be fetched from Nitro. The Nitro session stored at '<temp>/session.json' expired at 2026-07-29 11:00:00Z. Run 'nitro login' to sign in again. Falling back to the Fusion configuration that was downloaded at 2026-07-29 12:00:00Z, which may be out of date.
            """);
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_FailTheGateway_When_TheSessionExpiredWithoutACache()
    {
        // arrange
        WriteExpiredSession();
        var harness = CompositionHarness.Create(CreateCoordinator(new TestNitroEnvironment()), waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        var exception = await Assert.ThrowsAsync<DistributedApplicationException>(
            () => harness.Composition.ComposeOnGatewayStartAsync(
                gateway,
                model,
                compositionGate,
                TestContext.Current.CancellationToken));

        // assert
        $"""
        Exception: {Normalize(exception.Message)}
        Requests: {_server.Requests.Count}
        Errors:
        {Normalize(DescribeEntries(harness, LogLevel.Error))}
        """.MatchInlineSnapshot(
            """
            Exception: The GraphQL schema composition for 'gateway' failed: The Nitro session stored at '<temp>/session.json' expired at 2026-07-29 11:00:00Z. Run 'nitro login' to sign in again.
            Requests: 0
            Errors:
            The GraphQL schema composition for 'gateway' failed: The Nitro session stored at '<temp>/session.json' expired at 2026-07-29 11:00:00Z. Run 'nitro login' to sign in again.
            """);
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_UseTheApiOfTheGateway_When_ASubgraphSelectsAnApiAsWell()
    {
        // arrange
        await ServeSeedAsync();
        var harness = CompositionHarness.Create(CreateCoordinator(), waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId, SubgraphApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        var request = Assert.Single(
            _server.Requests,
            request => request.Path.StartsWith("/api/v1/apis/", StringComparison.Ordinal));

        Assert.Equal(
            $"/api/v1/apis/{GatewayApiId}/fusion/configurations/latest/download",
            request.Path);
    }

    [Fact]
    public async Task ReportNitroConfigurationDiagnostics_Should_Warn_When_AnApiIdCannotTakeEffect()
    {
        // arrange
        var harness = CompositionHarness.Create(coordinator: null, waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId, SubgraphApiId);

        // act
        harness.Composition.ReportNitroConfigurationDiagnostics(model, [gateway]);

        // assert
        DescribeEntries(harness, LogLevel.Warning).MatchInlineSnapshot(
            """
            The resource products selects the Nitro API QXBpCnByb2R1Y3Rz, but no Nitro stage is configured. Call AddNitroComposition(stage: ...) on the distributed application builder so the API ID takes effect.
            The resource gateway selects the Nitro API QXBpCmdhdGV3YXk, but no Nitro stage is configured. Call AddNitroComposition(stage: ...) on the distributed application builder so the API ID takes effect.
            """);
    }

    [Fact]
    public async Task ReportNitroConfigurationDiagnostics_Should_Warn_When_NoGatewaySelectsAnApi()
    {
        // arrange
        var harness = CompositionHarness.Create(CreateCoordinator(), waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, gatewayApiId: null);

        // act
        harness.Composition.ReportNitroConfigurationDiagnostics(model, [gateway]);

        // assert
        DescribeEntries(harness, LogLevel.Warning).MatchInlineSnapshot(
            "Nitro is added for the stage production, but no composed schema selects a Nitro API. "
            + "Call WithNitroApiId on the gateway that composes against the Fusion configuration "
            + "of Nitro.");
    }

    [Fact]
    public async Task ReportNitroConfigurationDiagnostics_Should_StaySilent_When_TheGatewaySelectsAnApi()
    {
        // arrange
        var harness = CompositionHarness.Create(CreateCoordinator(), waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);

        // act
        harness.Composition.ReportNitroConfigurationDiagnostics(model, [gateway]);

        // assert
        Assert.Equal(string.Empty, DescribeEntries(harness, LogLevel.Warning));
    }

    [Fact]
    public async Task AddNitroPortalUrlsAsync_Should_AttachDerivedPortal_When_GatewayUsesNitro()
    {
        // arrange
        var harness = CompositionHarness.Create(CreateCoordinator(), waitForRunningState: true);
        var (_, gateway) = await CreateModelAsync(harness, GatewayApiId);

        // act
        await harness.Composition.AddNitroPortalUrlsAsync(
            [gateway],
            TestContext.Current.CancellationToken);

        // assert
        var annotation = Assert.Single(
            gateway.Annotations.OfType<ResourceUrlAnnotation>(),
            url => url.DisplayText == "🌐 Nitro");
        $"""
        Target: {annotation.Url}
        Display: {annotation.DisplayText}
        Location: {annotation.DisplayLocation}
        """
            .Replace(_server.BaseAddress.OriginalString, "<api>", StringComparison.Ordinal)
            .MatchInlineSnapshot(
            """
            Target: <api>/ui
            Display: 🌐 Nitro
            Location: SummaryAndDetails
            """);
    }

    [Fact]
    public async Task AddNitroPortalUrlsAsync_Should_UseOverrideVerbatim_When_PortalIsConfigured()
    {
        // arrange
        var portalUrl = new Uri("https://portal.example.test/custom?tenant=abc");
        var harness = CompositionHarness.Create(CreateCoordinator(), portalUrl);
        var (_, gateway) = await CreateModelAsync(harness, GatewayApiId);

        // act
        await harness.Composition.AddNitroPortalUrlsAsync(
            [gateway],
            TestContext.Current.CancellationToken);

        // assert
        var annotation = Assert.Single(
            gateway.Annotations.OfType<ResourceUrlAnnotation>(),
            url => url.DisplayText == "🌐 Nitro");
        Assert.Equal(portalUrl.OriginalString, annotation.Url);
    }

    [Fact]
    public async Task AddNitroPortalUrlsAsync_Should_SkipLink_When_ResolutionFails()
    {
        // arrange
        var harness = CompositionHarness.Create(
            CreateCoordinator(new ThrowingNitroEnvironment()),
            waitForRunningState: true);
        var (_, gateway) = await CreateModelAsync(harness, GatewayApiId);

        // act
        await harness.Composition.AddNitroPortalUrlsAsync(
            [gateway],
            TestContext.Current.CancellationToken);

        // assert
        Assert.Empty(gateway.Annotations.OfType<ResourceUrlAnnotation>());
        DescribeEntries(harness, LogLevel.Warning).MatchInlineSnapshot(
            "The Nitro Portal URL could not be resolved. The informational link will not be added.");
    }

    [Fact]
    public async Task AddNitroPortalUrlsAsync_Should_NotAttachPortal_When_GatewayIsLocal()
    {
        // arrange
        var harness = CompositionHarness.Create(CreateCoordinator(), waitForRunningState: true);
        var (_, gateway) = await CreateModelAsync(harness, gatewayApiId: null);

        // act
        await harness.Composition.AddNitroPortalUrlsAsync(
            [gateway],
            TestContext.Current.CancellationToken);

        // assert
        Assert.Empty(gateway.Annotations.OfType<ResourceUrlAnnotation>());
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_ValidateAutomatically_When_GatewayUsesNitro()
    {
        // arrange
        await ServeSeedAsync();
        var validator = new RecordingSchemaValidator(blockUntilReleased: true);
        var harness = CompositionHarness.Create(
            CreateCoordinator(validator),
            notifier: new NoopValidationNotifier(),
            waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
                gateway,
                model,
                compositionGate,
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        await validator.Started.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        var validationWasStillBlocked = validator.IsBlocked;
        validator.Release();
        await WaitForValidationReportAsync(
            harness.ValidationCoordinator,
            gateway.Name,
            report => report.Status is NitroSchemaValidationStatus.Unavailable);
        harness.Lifetime.StopApplication();

        // assert
        $"""
        Archive installed: {File.Exists(_gatewayArchivePath)}
        Composition gate count: {compositionGate.CurrentCount}
        Validation calls: {validator.SchemaHashes.Count}
        Validation blocked after composition: {validationWasStillBlocked}
        Validation status: {harness.ValidationCoordinator.GetLatestReport(gateway.Name)?.Status}
        """.MatchInlineSnapshot(
            """
            Archive installed: True
            Composition gate count: 1
            Validation calls: 1
            Validation blocked after composition: True
            Validation status: Unavailable
            """);
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_NotValidate_When_SchemaValidationIsDisabled()
    {
        // arrange
        await ServeSeedAsync();
        var validator = new RecordingSchemaValidator(blockUntilReleased: false);
        var harness = CompositionHarness.Create(
            CreateCoordinator(validator),
            notifier: new NoopValidationNotifier(),
            waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(
            harness,
            GatewayApiId,
            disableSchemaValidation: true);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);
        harness.Lifetime.StopApplication();

        // assert
        $"""
        Archive installed: {File.Exists(_gatewayArchivePath)}
        Validation calls: {validator.SchemaHashes.Count}
        Validation report: {harness.ValidationCoordinator.GetLatestReport(gateway.Name)?.Status.ToString() ?? "none"}
        """.MatchInlineSnapshot(
            """
            Archive installed: True
            Validation calls: 0
            Validation report: none
            """);
    }

    [Fact]
    public async Task ComposeOnGatewayStartAsync_Should_NotResubmitValidation_When_RestartSchemaIsUnchanged()
    {
        // arrange
        await ServeSeedAsync();
        var validator = new RecordingSchemaValidator(blockUntilReleased: false);
        var harness = CompositionHarness.Create(
            CreateCoordinator(validator),
            notifier: new NoopValidationNotifier(),
            waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);

        // act
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);
        await WaitForValidationReportAsync(
            harness.ValidationCoordinator,
            gateway.Name,
            _ => true);
        await harness.Composition.ComposeOnGatewayStartAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);
        harness.Lifetime.StopApplication();

        // assert
        $"""
        Archive installed: {File.Exists(_gatewayArchivePath)}
        Validation calls: {validator.SchemaHashes.Count}
        Distinct schema hashes: {validator.SchemaHashes.Distinct(StringComparer.Ordinal).Count()}
        """.MatchInlineSnapshot(
            """
            Archive installed: True
            Validation calls: 1
            Distinct schema hashes: 1
            """);
    }

    [Fact]
    public async Task ExecuteRecomposeCommandAsync_Should_ComposeOnceAndValidateOnlyChangedSchema()
    {
        // arrange
        await ServeSeedAsync();
        var validator = new RecordingSchemaValidator(blockUntilReleased: false);
        var coordinator = CreateCoordinator(validator);
        var harness = CompositionHarness.Create(
            coordinator,
            notifier: new NoopValidationNotifier(),
            waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);
        await coordinator.AcquireSeedAsync(
            gateway.Name,
            GatewayApiId,
            new FakeLogger<NitroSchemaCompositionTests>(),
            TestContext.Current.CancellationToken);

        // act
        var first = await harness.Composition.ExecuteRecomposeCommandAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);
        var firstReport = await WaitForValidationReportAsync(
            harness.ValidationCoordinator,
            gateway.Name,
            _ => true);
        var compositionsAfterFirst = CountRecompositions(harness);

        var unchanged = await harness.Composition.ExecuteRecomposeCommandAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);
        var validationsAfterUnchanged = validator.SchemaHashes.Count;

        _productsServer.SchemaDocument = "type Query { product: String @deprecated }";
        var changed = await harness.Composition.ExecuteRecomposeCommandAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);
        await WaitForValidationReportAsync(
            harness.ValidationCoordinator,
            gateway.Name,
            report => !string.Equals(
                report.SchemaHash,
                firstReport.SchemaHash,
                StringComparison.Ordinal));
        harness.Lifetime.StopApplication();

        // assert
        $"""
        First: {first.Success} ({first.Message})
        Unchanged: {unchanged.Success} ({unchanged.Message})
        Changed: {changed.Success} ({changed.Message})
        Compositions after first command: {compositionsAfterFirst}
        Validations after unchanged command: {validationsAfterUnchanged}
        Validations after changed command: {validator.SchemaHashes.Count}
        Gate count: {compositionGate.CurrentCount}
        """.MatchInlineSnapshot(
            """
            First: True (Schema composition completed)
            Unchanged: True (Schema composition completed)
            Changed: True (Schema composition completed)
            Compositions after first command: 1
            Validations after unchanged command: 1
            Validations after changed command: 2
            Gate count: 1
            """);
    }

    [Fact]
    public async Task ExecuteRecomposeCommandAsync_Should_DownloadAndAdoptFreshSeedBeforeComposition()
    {
        // arrange
        await ServeSeedAsync();
        var coordinator = CreateCoordinator();
        var harness = CompositionHarness.Create(coordinator, waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);
        await coordinator.AcquireSeedAsync(
            gateway.Name,
            GatewayApiId,
            new FakeLogger<NitroSchemaCompositionTests>(),
            TestContext.Current.CancellationToken);
        var previousHash = coordinator.GetSeed(gateway.Name)!.SchemaHash;
        await ServeUpdatedSeedAsync();

        // act
        var result = await harness.Composition.ExecuteRecomposeCommandAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        $"""
        Result: {result.Success} ({result.Message})
        Downloads: {GetDownloadCount()}
        Source schemas: {await ReadSourceSchemaNamesAsync()}
        Seed changed: {coordinator.GetSeed(gateway.Name)!.SchemaHash != previousHash}
        """.MatchInlineSnapshot(
            """
            Result: True (Schema composition completed)
            Downloads: 2
            Source schemas: inventory, products
            Seed changed: True
            """);
    }

    [Fact]
    public async Task ExecuteRecomposeCommandAsync_Should_FallBackToHeldSeed_WhenDownloadFails()
    {
        // arrange
        await ServeSeedAsync();
        var coordinator = CreateCoordinator();
        var harness = CompositionHarness.Create(coordinator, waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);
        await coordinator.AcquireSeedAsync(
            gateway.Name,
            GatewayApiId,
            new FakeLogger<NitroSchemaCompositionTests>(),
            TestContext.Current.CancellationToken);
        _server.DownloadHandler = _ =>
            FakeNitroResponse.Status(StatusCodes.Status503ServiceUnavailable);

        // act
        var result = await harness.Composition.ExecuteRecomposeCommandAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            "True|2|orders, products, reviews",
            $"{result.Success}|{GetDownloadCount()}|{await ReadSourceSchemaNamesAsync()}");
    }

    [Fact]
    public async Task RunGuardedRecompositionAsync_Should_AdoptStagedSeedWithoutDownloading()
    {
        // arrange
        await ServeSeedAsync();
        var coordinator = CreateCoordinator();
        var harness = CompositionHarness.Create(coordinator, waitForRunningState: true);
        var (model, gateway) = await CreateModelAsync(harness, GatewayApiId);
        using var compositionGate = new SemaphoreSlim(1, 1);
        await coordinator.AcquireSeedAsync(
            gateway.Name,
            GatewayApiId,
            new FakeLogger<NitroSchemaCompositionTests>(),
            TestContext.Current.CancellationToken);
        await ServeUpdatedSeedAsync();
        var refresh = await coordinator.DownloadFreshSeedAsync(
            gateway.Name,
            GatewayApiId,
            "configuration-2",
            new FakeLogger<NitroSchemaCompositionTests>(),
            suppressProviderLogs: false,
            TestContext.Current.CancellationToken);
        coordinator.StageCandidate(gateway.Name, refresh.Candidate!);
        var downloadsBeforeComposition = GetDownloadCount();

        // act
        await harness.Composition.RunGuardedRecompositionAsync(
            gateway,
            model,
            compositionGate,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            $"{downloadsBeforeComposition}|{downloadsBeforeComposition}|inventory, products|False",
            $"{downloadsBeforeComposition}|{GetDownloadCount()}|{await ReadSourceSchemaNamesAsync()}|"
            + $"{coordinator.GetStagedCandidate(gateway.Name) is not null}");
    }

    private async Task<(DistributedApplicationModel Model, IResourceWithEndpoints Gateway)> CreateModelAsync(
        CompositionHarness harness,
        string? gatewayApiId,
        string? productsApiId = null,
        bool disableSchemaValidation = false)
    {
        var builder = DistributedApplication.CreateBuilder();
        var products = builder
            .AddProject("products", _productsProjectFile)
            .WithHttpEndpoint(name: "http")
            .WithGraphQLHttpEndpoint();

        if (productsApiId is not null)
        {
            products.WithNitroApiId(productsApiId);
        }

        var gateway = builder
            .AddProject("gateway", _gatewayProjectFile)
            .WithNitroComposition(
                disableValidation: disableSchemaValidation)
            .WithReference(products);

        if (gatewayApiId is not null)
        {
            gateway.WithNitroApiId(gatewayApiId);
        }

        var model = new DistributedApplicationModel(builder.Resources);
        products.Resource.AllocateHttpEndpoint(_productsServer.Port);
        await harness.Notifications.PublishUpdateAsync(
            products.Resource,
            snapshot => snapshot with { State = KnownResourceStates.Running });

        return (model, model.GetGraphQLCompositionResources().Single());
    }

    private NitroSeedCoordinator CreateCoordinator()
        => CreateCoordinator(
            CreateDefaultEnvironment());

    private NitroSeedCoordinator CreateCoordinator(INitroSchemaValidator validator)
        => CreateCoordinator(CreateDefaultEnvironment(), validator);

    private NitroSeedCoordinator CreateCoordinator(
        INitroEnvironment environment,
        INitroSchemaValidator? validator = null)
        => new(
            Stage,
            new NitroConnectionResolver(
                new NitroSessionManager(
                    new NitroSessionReader(_directory.GetPath("session.json"), TimeSpan.Zero),
                    new NitroTokenRefreshClient(_httpClient),
                    _timeProvider,
                    NitroDefaults.AccessTokenExpiryGrace),
                environment,
                NitroDefaults.ApiUrl),
            new NitroSeedProvider(
                new NitroFusionConfigurationDownloader(
                    _httpClient,
                    new NitroDownloadRetryPolicy(
                        attemptsWithCachedSeed: 1,
                        attemptsWithoutCachedSeed: 1,
                        TimeSpan.Zero),
                    TimeProvider.System),
                new NitroSeedCache(_directory.GetPath("cache"), _timeProvider),
                new NitroApiLookupClient(
                    GraphQLHttpClient.Create(_httpClient, disposeHttpClient: false))),
            validator
                ?? new NitroSchemaValidator(
                    GraphQLHttpClient.Create(_httpClient, disposeHttpClient: false),
                    _timeProvider,
                    new FakeLogger<NitroSchemaValidator>()),
            new NoopStageUpdateClient(),
            new NitroCompositionSettingsClient(
                GraphQLHttpClient.Create(_httpClient, disposeHttpClient: false)),
            _directory.GetPath("run"),
            initialAutoUpdate: true);

    private TestNitroEnvironment CreateDefaultEnvironment()
        => new(
            (NitroEnvironmentVariables.CloudUrl, _server.BaseAddress.AbsoluteUri),
            (NitroEnvironmentVariables.ApiKey, "nitro-api-key"));

    private sealed class NoopStageUpdateClient : INitroStageUpdateClient
    {
        public Task<NitroStageSubscription> SubscribeAsync(
            NitroConnection connection,
            string apiId,
            string stage,
            CancellationToken cancellationToken)
            => Task.FromException<NitroStageSubscription>(
                new InvalidOperationException("The composition harness does not run a stage monitor."));

        public Task<NitroStageSnapshot?> GetLatestSnapshotAsync(
            NitroConnection connection,
            string apiId,
            string stage,
            CancellationToken cancellationToken)
            => Task.FromResult<NitroStageSnapshot?>(null);
    }

    private static int CountRecompositions(CompositionHarness harness)
        => harness.Logger.Collector.GetSnapshot().Count(
            entry => entry.Level is LogLevel.Information
                && entry.Message.StartsWith(
                    "Recomposing GraphQL schema for ",
                    StringComparison.Ordinal));

    private static async Task<NitroSchemaValidationReport> WaitForValidationReportAsync(
        NitroSchemaValidationCoordinator coordinator,
        string resourceName,
        Func<NitroSchemaValidationReport, bool> predicate)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        while (coordinator.GetLatestReport(resourceName) is not { } report
            || !predicate(report))
        {
            await Task.Delay(10, timeout.Token);
        }

        return coordinator.GetLatestReport(resourceName)!;
    }

    /// <summary>
    /// Serves the Fusion configuration of Nitro: an outdated products schema that the local one
    /// replaces, a schema with a development URL and a schema without one.
    /// </summary>
    private async Task ServeSeedAsync()
    {
        var archive = await NitroTestArchive.CreateAsync(
            TestContext.Current.CancellationToken,
            new NitroTestSourceSchema(
                "products",
                "type Query { staleProduct: String }",
                CreateSettings("products", "https://stale.example.com/graphql")),
            new NitroTestSourceSchema(
                "orders",
                "type Query { order: String }",
                """
                {
                  "name": "orders",
                  "transports": {
                    "http": {
                      "url": "{{ORDERS_URL}}"
                    }
                  },
                  "environments": {
                    "production": {
                      "ORDERS_URL": "https://orders.example.com/graphql"
                    }
                  }
                }
                """),
            new NitroTestSourceSchema(
                "reviews",
                "type Query { review: String }",
                """
                {
                  "name": "reviews",
                  "transports": {
                    "http": {
                      "url": "{{REVIEWS_URL}}",
                      "devUrl": "{{REVIEWS_DEV_URL}}"
                    }
                  },
                  "environments": {
                    "Aspire": {
                      "REVIEWS_URL": "https://reviews.aspire.example.com/graphql",
                      "REVIEWS_DEV_URL": "https://reviews.aspire.example.com/graphql"
                    },
                    "production": {
                      "REVIEWS_URL": "https://reviews.example.com/graphql",
                      "REVIEWS_DEV_URL": "https://reviews.dev.example.com/graphql"
                    }
                  }
                }
                """));

        _server.DownloadHandler = _ => FakeNitroResponse.Archive(archive);
    }

    private static FakeNitroResponse CreateCompositionSettingsResponse()
        => FakeNitroResponse.Json(
            """
            {
              "data": {
                "node": {
                  "stage": {
                    "compositionSettings": {
                      "allowNonResolvableInterfaceObjects": true,
                      "cacheControlMergeBehavior": "INCLUDE",
                      "defaultListSize": 25,
                      "enableGlobalObjectIdentification": false,
                      "enumValuesMergeBehavior": "UNION",
                      "excludeByTag": [
                        "internal"
                      ],
                      "nodeResolution": "GATEWAY",
                      "removeUnreferencedDefinitions": false,
                      "shareableFieldRuntimeTypeRouting": "COMMON_RUNTIME_TYPES",
                      "tagMergeBehavior": "INCLUDE_PRIVATE"
                    }
                  }
                }
              }
            }
            """);

    private static FakeNitroResponse CreateEmptyCompositionSettingsResponse()
        => FakeNitroResponse.Json(
            """
            {
              "data": {
                "node": {
                  "stage": {
                    "compositionSettings": null
                  }
                }
              }
            }
            """);

    private async Task ServeUpdatedSeedAsync()
    {
        var archive = await NitroTestArchive.CreateAsync(
            TestContext.Current.CancellationToken,
            new NitroTestSourceSchema(
                "products",
                "type Query { staleProduct: String }",
                CreateSettings("products", "https://stale.example.com/graphql")),
            new NitroTestSourceSchema(
                "inventory",
                "type Query { inventory: Int }",
                CreateSettings("inventory", "https://inventory.example.com/graphql")));

        _server.DownloadHandler = _ => FakeNitroResponse.Archive(archive);
    }

    private async Task PrimeTheCacheAsync()
    {
        await ServeSeedAsync();

        var acquisition = await CreateCoordinator().AcquireSeedAsync(
            "gateway",
            GatewayApiId,
            new FakeLogger<NitroSchemaCompositionTests>(),
            TestContext.Current.CancellationToken);

        Assert.NotNull(acquisition.Seed);
    }

    private void WriteExpiredSession()
    {
        var header = Base64UrlEncode("""{"alg":"RS256","typ":"JWT"}""");
        var payload = Base64UrlEncode(
            JsonSerializer.Serialize(
                new Dictionary<string, string>
                {
                    ["api_url"] = _server.BaseAddress.AbsoluteUri
                }));
        var accessToken = $"{header}.{payload}.signature";

        _directory.WriteFile(
            "session.json",
            $$"""
            {
              "email": "dev@example.com",
              "tokens": {
                "accessToken": "{{accessToken}}",
                "expiresAt": "2026-07-29T11:00:00+00:00"
              },
              "workspace": {
                "id": "V29ya3NwYWNlCmRlbW8",
                "name": "demo"
              }
            }
            """);
    }

    private static string Base64UrlEncode(string value)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static string CreateSettings(string name, string url)
        => $$"""
        {
          "name": "{{name}}",
          "transports": {
            "http": {
              "url": "{{url}}"
            }
          }
        }
        """;

    private async Task<string> DescribeArchiveAsync(CancellationToken cancellationToken)
    {
        using var archive = FusionArchive.Open(_gatewayArchivePath);
        var sourceSchemaNames = await archive.GetSourceSchemaNamesAsync(cancellationToken);
        using var products = await archive.TryGetSourceSchemaConfigurationAsync(
            "products",
            cancellationToken);
        using var gatewayConfiguration = await archive.TryGetGatewayConfigurationAsync(
            WellKnownVersions.LatestGatewayFormatVersion,
            cancellationToken);
        var settings = JsonSerializer.Serialize(
            gatewayConfiguration!.Settings.RootElement,
            new JsonSerializerOptions { WriteIndented = true });

        return Normalize(
            $"""
            Source schemas: {string.Join(", ", sourceSchemaNames)}
            products document: {await ReadSchemaAsync(products!, cancellationToken)}
            Gateway settings:
            {settings}
            """);
    }

    private async Task<string> ReadSourceSchemaNamesAsync()
        => string.Join(
            ", ",
            await NitroTestArchive.ReadSourceSchemaNamesAsync(
                _gatewayArchivePath,
                TestContext.Current.CancellationToken));

    private static async Task<string> ReadSchemaAsync(
        SourceSchemaConfiguration configuration,
        CancellationToken cancellationToken)
    {
        await using var stream = await configuration.OpenReadSchemaAsync(cancellationToken);
        using var reader = new StreamReader(stream);

        return (await reader.ReadToEndAsync(cancellationToken)).Trim();
    }

    private int GetDownloadCount()
        => _server.Requests.Count(request =>
            request.Path.StartsWith("/api/v1/apis/", StringComparison.Ordinal));

    private string DescribeWarnings(CompositionHarness harness)
        => Normalize(DescribeEntries(harness, LogLevel.Warning));

    private static string DescribeEntries(CompositionHarness harness, LogLevel level)
        => string.Join(
            Environment.NewLine,
            harness.Logger.Collector.GetSnapshot()
                .Where(entry => entry.Level == level)
                .Select(entry => entry.Message));

    private static string GetFallbackWarning(CompositionHarness harness)
        => Assert.Single(
                harness.Logger.Collector.GetSnapshot(),
                entry => entry.Message.StartsWith(
                    "A fresh Fusion configuration could NOT be fetched",
                    StringComparison.Ordinal))
            .Message;

    private string Normalize(string value)
        => value
            .Replace(_server.BaseAddress.AbsoluteUri, "https://nitro.test/", StringComparison.Ordinal)
            .Replace(
                $"http://127.0.0.1:{_productsServer.Port}",
                "<products>",
                StringComparison.Ordinal)
            .Replace(_directory.Path, "<temp>", StringComparison.Ordinal);

    private sealed class RecordingSchemaValidator(bool blockUntilReleased)
        : INitroSchemaValidator
    {
        private readonly TaskCompletionSource _started =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<string> SchemaHashes { get; } = [];

        public Task Started => _started.Task;

        public bool IsBlocked => blockUntilReleased && !_release.Task.IsCompleted;

        public void Release() => _release.TrySetResult();

        public async Task<NitroSchemaValidationReport> ValidateAsync(
            NitroConnection connection,
            string apiId,
            string stage,
            byte[] schema,
            string schemaHash,
            CancellationToken cancellationToken)
        {
            SchemaHashes.Enqueue(schemaHash);
            _started.TrySetResult();

            if (blockUntilReleased)
            {
                await _release.Task.WaitAsync(cancellationToken);
                return NitroSchemaValidationReport.Unavailable(
                    schemaHash,
                    "Nitro is unavailable.",
                    DateTimeOffset.UtcNow,
                    "request-unavailable");
            }

            return NitroSchemaValidationReport.Passed(
                schemaHash,
                $"request-{SchemaHashes.Count}",
                DateTimeOffset.UtcNow);
        }
    }

    private sealed class NoopValidationNotifier : INitroSchemaValidationNotifier
    {
        public void NotifyViolations(string gatewayName, string message)
        {
        }

        public void NotifyRestored(string message)
        {
        }
    }

    private sealed class RecordingCompositionNotifier : INitroCompositionNotifier
    {
        private readonly ConcurrentQueue<string> _messages = [];

        public IReadOnlyList<string> Messages => [.. _messages];

        public void NotifyFailure(string gatewayName, string message)
            => _messages.Enqueue($"{gatewayName}: {message}");
    }

    private sealed class ThrowingNitroEnvironment : INitroEnvironment
    {
        public string? GetVariable(string name)
            => throw new InvalidOperationException("The environment is unavailable.");
    }
}
