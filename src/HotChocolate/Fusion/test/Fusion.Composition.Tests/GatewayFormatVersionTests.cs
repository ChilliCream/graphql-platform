using System.IO.Compression;
using System.Text.Json;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Packaging;

namespace HotChocolate.Fusion;

public sealed class GatewayFormatVersionTests
{
    private const string HttpSchema = """
        type Query {
            version: String @http(route: "https://example.com/version", selection: "version")
        }
        """;

    private const string MapSchema = """
        type Query {
            version: Int @map(selection: "$(1)")
        }
        """;

    [Theory]
    [InlineData(HttpSchema)]
    [InlineData(MapSchema)]
    public async Task Compose_ConnectorSchema_Should_WriteGatewayFormat_2_1(string schema)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var stream = new MemoryStream();

        // act
        var composedSchema = await CreateArchiveAsync(stream, cancellationToken, schema);

        // assert
        using var archive = FusionArchive.Open(stream, leaveOpen: true);
        Assert.Equal([new Version(2, 1, 0)], await archive.GetSupportedGatewayFormatsAsync(cancellationToken));
        using var legacyConfiguration = await archive.TryGetGatewayConfigurationAsync(
            new Version(2, 0, 0),
            cancellationToken);
        Assert.Null(legacyConfiguration);
        Assert.Equal(composedSchema, await ReadGatewaySchemaAsync(archive, new Version(2, 1, 0), cancellationToken));
        AssertGatewayEntries(stream, "2.1.0");
    }

    [Fact]
    public async Task Compose_PlainSchemas_Should_KeepGatewayFormat_2_0()
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var stream = new MemoryStream();

        // act
        var composedSchema = await CreateArchiveAsync(
            stream,
            cancellationToken,
            "type Query { product: String }",
            "type Query { review: String }");

        // assert
        using var archive = FusionArchive.Open(stream, leaveOpen: true);
        Assert.Equal([new Version(2, 0, 0)], await archive.GetSupportedGatewayFormatsAsync(cancellationToken));
        Assert.Equal(composedSchema, await ReadGatewaySchemaAsync(archive, new Version(2, 0, 0), cancellationToken));
        AssertGatewayEntries(stream, "2.0.0");
    }

    [Theory]
    [InlineData("""
        type Query {
            field(x: Int @require(field: "$(1)->add(1)")): Int
        }
        """)]
    [InlineData("""
        type Query {
            field(locale: String @require(field: "$context.locale")): String
        }

        input RouterContext @routerContext {
            locale: String @fromEnvironmentVariable(name: "LOCALE")
        }
        """)]
    public async Task Compose_Should_WriteGatewayFormat_2_1_When_RequireUsesExtendedSyntax(string schema)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var stream = new MemoryStream();

        // act
        var composedSchema = await CreateArchiveAsync(stream, cancellationToken, schema);

        // assert
        using var archive = FusionArchive.Open(stream, leaveOpen: true);
        Assert.Equal([new Version(2, 1, 0)], await archive.GetSupportedGatewayFormatsAsync(cancellationToken));
        Assert.Equal(composedSchema, await ReadGatewaySchemaAsync(archive, new Version(2, 1, 0), cancellationToken));
        AssertGatewayEntries(stream, "2.1.0");
    }

    [Fact]
    public async Task Compose_Should_AdvertiseOnlyGatewayFormat_2_1_When_UpdatingPlainArchiveWithConnector()
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var stream = new MemoryStream();
        await CreateArchiveAsync(stream, cancellationToken, "type Query { product: String }");

        // act
        string composedSchema;
        using (var archive = FusionArchive.Open(stream, FusionArchiveMode.Update, leaveOpen: true))
        {
            composedSchema = await ComposeAsync(archive, cancellationToken, [HttpSchema]);
        }

        stream.Position = 0;

        // assert
        using var updatedArchive = FusionArchive.Open(stream, leaveOpen: true);
        Assert.Equal([new Version(2, 1, 0)], await updatedArchive.GetSupportedGatewayFormatsAsync(cancellationToken));
        // Old plain ZIP entries can remain, but they are no longer selectable through the archive metadata.
        using var legacyConfiguration = await updatedArchive.TryGetGatewayConfigurationAsync(
            new Version(2, 0, 0),
            cancellationToken);
        Assert.Null(legacyConfiguration);
        Assert.Equal(
            composedSchema,
            await ReadGatewaySchemaAsync(updatedArchive, new Version(2, 1, 0), cancellationToken));
    }

    private static async Task<string> CreateArchiveAsync(
        MemoryStream stream,
        CancellationToken cancellationToken,
        params string[] schemas)
    {
        string composedSchema;
        using (var archive = FusionArchive.Create(stream, leaveOpen: true))
        {
            composedSchema = await ComposeAsync(archive, cancellationToken, schemas);
        }

        stream.Position = 0;
        return composedSchema;
    }

    private static async Task<string> ComposeAsync(
        FusionArchive archive,
        CancellationToken cancellationToken,
        string[] schemas)
    {
        var sourceSchemas = new Dictionary<string, LocalSourceSchema>(StringComparer.Ordinal);
        try
        {
            for (var i = 0; i < schemas.Length; i++)
            {
                var name = $"Source{i}";
                var settings = JsonDocument.Parse($$"""{ "name": "{{name}}" }""");
                sourceSchemas.Add(name, new LocalSourceSchema(new SourceSchemaText(name, schemas[i]), settings, null));
            }

            var log = new CompositionLog();
            var result = await CompositionHelper.ComposeAsync(
                log,
                sourceSchemas,
                archive,
                "Development",
                preferDevUrls: false,
                compositionSettings: null,
                legacyArchive: null,
                cancellationToken);

            Assert.True(result.IsSuccess, string.Join(Environment.NewLine, log.Select(entry => entry.Message)));
            return result.Value + Environment.NewLine;
        }
        finally
        {
            foreach (var sourceSchema in sourceSchemas.Values)
            {
                sourceSchema.Settings.Dispose();
            }
        }
    }

    private static async Task<string?> ReadGatewaySchemaAsync(
        FusionArchive archive,
        Version version,
        CancellationToken cancellationToken)
    {
        using var configuration = await archive.TryGetGatewayConfigurationAsync(version, cancellationToken);
        if (configuration is null)
        {
            return null;
        }

        await using var stream = await configuration.OpenReadSchemaAsync(cancellationToken);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    private static void AssertGatewayEntries(MemoryStream stream, string version)
    {
        using var copy = new MemoryStream(stream.ToArray());
        using var zip = new ZipArchive(copy, ZipArchiveMode.Read);
        Assert.Equal(
            [
                $"gateway/{version}/gateway-settings.json",
                $"gateway/{version}/gateway.graphqls",
                $"gateway/{version}/planning-fingerprint"
            ],
            zip.Entries.Select(entry => entry.FullName)
                .Where(name => name.StartsWith("gateway/", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal));
    }
}
