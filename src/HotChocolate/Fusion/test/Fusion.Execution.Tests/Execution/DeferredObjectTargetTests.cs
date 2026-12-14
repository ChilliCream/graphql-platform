using System.Collections.Concurrent;
using System.Text.Json;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;
using static HotChocolate.Fusion.Policies.PolicyExecutionTestBase;

namespace HotChocolate.Fusion.Execution;

public sealed class DeferredObjectTargetTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_DeliverBothProducts_When_MarketsShareALookup()
    {
        // arrange
        const string query = """
            { regions: markets { product { name ... @defer(label: "outer") { details: summary } } } }
            """;
        string?[] markets = ["1", "1"];

        // act
        var (payloads, lookedUpIds) = await ExecuteAsync(query, markets, []);

        // assert
        Assert.Equal(new[] { "1" }, lookedUpIds);
        payloads.MatchInlineSnapshots([
            """
            {"data":{"regions":[{"product":{"name":"Product-1"}},{"product":{"name":"Product-1"}}]},"pending":[{"id":"0","path":["regions"],"label":"outer"}],"hasNext":true}
            """,
            """
            {"incremental":[{"id":"0","subPath":[0,"product"],"data":{"details":"summary-1"}},{"id":"0","subPath":[1,"product"],"data":{"details":"summary-1"}}],"completed":[{"id":"0"}],"hasNext":false}
            """]);
    }

    [Fact]
    public async Task Execute_Should_PreserveSparsePositions_When_AliasedTargetsHaveASingularSuffix()
    {
        // arrange
        const string query = """
            { regions: markets { stand: display { item: product { title: name ... @defer(label: "outer") { details: summary } } } } }
            """;
        string?[] markets = ["2", null, "1", "2"];

        // act
        var (payloads, lookedUpIds) = await ExecuteAsync(query, markets, []);

        // assert
        Assert.Equal(new[] { "1", "2" }, lookedUpIds);
        payloads.MatchInlineSnapshots([
            """
            {"data":{"regions":[{"stand":{"item":{"title":"Product-2"}}},null,{"stand":{"item":{"title":"Product-1"}}},{"stand":{"item":{"title":"Product-2"}}}]},"pending":[{"id":"0","path":["regions"],"label":"outer"}],"hasNext":true}
            """,
            """
            {"incremental":[{"id":"0","subPath":[0,"stand","item"],"data":{"details":"summary-2"}},{"id":"0","subPath":[2,"stand","item"],"data":{"details":"summary-1"}},{"id":"0","subPath":[3,"stand","item"],"data":{"details":"summary-2"}}],"completed":[{"id":"0"}],"hasNext":false}
            """]);
    }

    [Fact]
    public async Task Execute_Should_DeliverBothProducts_When_TargetsEndAtListIndices()
    {
        // arrange
        const string query = """
            { regions: products { name ... @defer(label: "outer") { details: summary } } }
            """;
        string?[] products = ["1", "1"];

        // act
        var (payloads, lookedUpIds) = await ExecuteAsync(query, products, []);

        // assert
        Assert.Equal(new[] { "1" }, lookedUpIds);
        payloads.MatchInlineSnapshots([
            """
            {"data":{"regions":[{"name":"Product-1"},{"name":"Product-1"}]},"pending":[{"id":"0","path":["regions"],"label":"outer"}],"hasNext":true}
            """,
            """
            {"incremental":[{"id":"0","subPath":[0],"data":{"details":"summary-1"}},{"id":"0","subPath":[1],"data":{"details":"summary-1"}}],"completed":[{"id":"0"}],"hasNext":false}
            """]);
    }

    [Fact]
    public async Task Execute_Should_DeliverOnlyVisitedTargets_When_MultipleListsPrecedeTheObjectSuffix()
    {
        // arrange
        const string query = """
            { shelves: groups { regions: markets { item: product { name ... @defer(label: "outer") { details: summary } } } } }
            """;
        string?[]?[] groups = [["1", null, "2"], null, [], ["2", "1"]];

        // act
        var (payloads, lookedUpIds) = await ExecuteAsync(query, [], groups);

        // assert
        Assert.Equal(new[] { "1", "2" }, lookedUpIds);
        payloads.MatchInlineSnapshots([
            """
            {"data":{"shelves":[{"regions":[{"item":{"name":"Product-1"}},null,{"item":{"name":"Product-2"}}]},null,{"regions":[]},{"regions":[{"item":{"name":"Product-2"}},{"item":{"name":"Product-1"}}]}]},"pending":[{"id":"0","path":["shelves"],"label":"outer"}],"hasNext":true}
            """,
            """
            {"incremental":[{"id":"0","subPath":[0,"regions",0,"item"],"data":{"details":"summary-1"}},{"id":"0","subPath":[0,"regions",2,"item"],"data":{"details":"summary-2"}},{"id":"0","subPath":[3,"regions",0,"item"],"data":{"details":"summary-2"}},{"id":"0","subPath":[3,"regions",1,"item"],"data":{"details":"summary-1"}}],"completed":[{"id":"0"}],"hasNext":false}
            """]);
    }

    private async Task<(List<string> Payloads, string[] LookedUpIds)> ExecuteAsync(
        string query,
        string?[] ids,
        string?[]?[] groups)
    {
        const string catalogSchema = """
            # name: catalog
            type Query { markets: [Market]! products: [Product]! groups: [Group]! }
            type Group { markets: [Market]! }
            type Market { product: Product display: Display }
            type Display { product: Product }
            type Product @key(fields: "id") { id: ID! name: String! }
            """;
        const string reviewsSchema = """
            # name: reviews
            type Query { productById(id: ID!): Product @lookup @internal }
            type Product @key(fields: "id") { id: ID! summary: String! }
            """;
        var lookedUpIds = new ConcurrentQueue<string>();
        using var catalog = CreateSourceSchema("catalog", builder => builder
            .AddDocumentFromString(catalogSchema.Replace(" @key(fields: \"id\")", "", StringComparison.Ordinal))
            .AddResolver("Query", "markets", () => ids)
            .AddResolver("Query", "products", () => ids)
            .AddResolver("Query", "groups", () => groups)
            .AddResolver("Group", "markets", c => c.Parent<string?[]>())
            .AddResolver("Market", "product", c => c.Parent<string>())
            .AddResolver("Market", "display", c => c.Parent<string>())
            .AddResolver("Display", "product", c => c.Parent<string>())
            .AddResolver("Product", "id", c => c.Parent<string>())
            .AddResolver("Product", "name", c => $"Product-{c.Parent<string>()}"));
        using var reviews = CreateSourceSchema("reviews", builder => builder
            .AddDocumentFromString(reviewsSchema
                .Replace(" @key(fields: \"id\")", "", StringComparison.Ordinal)
                .Replace(" @lookup @internal", "", StringComparison.Ordinal))
            .AddResolver("Query", "productById", c =>
            {
                var id = c.ArgumentValue<string>("id");
                lookedUpIds.Enqueue(id);
                return id;
            })
            .AddResolver("Product", "id", c => c.Parent<string>())
            .AddResolver("Product", "summary", c => $"summary-{c.Parent<string>()}"));
        var services = new ServiceCollection();
        services.AddHttpClient("catalog").ConfigurePrimaryHttpMessageHandler(catalog.CreateHandler);
        services.AddHttpClient("reviews").ConfigurePrimaryHttpMessageHandler(reviews.CreateHandler);
        services.AddGraphQLGateway()
            .AddHttpClientConfiguration("catalog", new Uri("http://localhost/graphql"))
            .AddHttpClientConfiguration("reviews", new Uri("http://localhost/graphql"))
            .AddInMemoryConfiguration(ComposeSchemaDocument(defaultListSize: 2, catalogSchema, reviewsSchema));

        var cancellationToken = TestContext.Current.CancellationToken;
        var executor = await services.BuildGatewayAsync(cancellationToken);
        await using var result = await executor.ExecuteAsync(CreateRequest(query).Build(), cancellationToken);
        var payloads = new List<string>();
        await foreach (var payload in result.ExpectResponseStream().ReadResultsAsync().WithCancellation(cancellationToken))
        {
            await using var item = payload;
            var json = JsonSerializer.Serialize(JsonElement.Parse(item.ToJson()));
            TestContext.Current.TestOutputHelper!.WriteLine(json);
            payloads.Add(json);
        }

        var observedIds = lookedUpIds.Order(StringComparer.Ordinal).ToArray();
        TestContext.Current.TestOutputHelper!.WriteLine($"Lookups: {string.Join(", ", observedIds)}");
        return (payloads, observedIds);
    }
}
