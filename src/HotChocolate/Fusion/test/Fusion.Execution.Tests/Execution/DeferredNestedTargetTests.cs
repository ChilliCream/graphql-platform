using System.Collections.Concurrent;
using System.Text.Json;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;
using static HotChocolate.Fusion.Policies.PolicyExecutionTestBase;

namespace HotChocolate.Fusion.Execution;

public sealed class DeferredNestedTargetTests : FusionTestBase
{
    private const string Query = """
        { shelves: groups { entries: products { key: id ... @defer { shown: optional } } } }
        """;

    private const string Initial = """
        {"data":{"shelves":[{"entries":[{"key":"one"},{"key":"two"}]},{"entries":[{"key":"three"}]}]},"pending":[{"id":"0","path":["shelves"]}],"hasNext":true}
        """;

    [Fact]
    public async Task Execute_Should_FillNestedTargets_When_LookupsSucceed()
    {
        // arrange
        string?[]?[] groups = [["one", "two"], ["three"]];

        // act
        var (payloads, lookedUpIds) = await ExecuteAsync(groups, []);

        // assert
        Assert.Equal(new[] { "one", "three", "two" }, lookedUpIds);
        payloads.MatchInlineSnapshots([
            Initial,
            """
            {"incremental":[{"id":"0","subPath":[0,"entries",0],"data":{"shown":"one"}},{"id":"0","subPath":[0,"entries",1],"data":{"shown":"two"}},{"id":"0","subPath":[1,"entries",0],"data":{"shown":"three"}}],"completed":[{"id":"0"}],"hasNext":false}
            """]);
    }

    [Fact]
    public async Task Execute_Should_RouteErrorsToMatchingNestedTargets_When_DetailsFail()
    {
        // arrange
        string?[]?[] groups = [["one", "two"], ["three"]];

        // act
        var (payloads, _) = await ExecuteAsync(groups, ["two", "three"]);

        // assert
        payloads.MatchInlineSnapshots([
            Initial,
            """
            {"incremental":[{"id":"0","subPath":[0,"entries",0],"data":{"shown":"one"}},{"id":"0","errors":[{"message":"detail failed","path":["shelves",0,"entries",1,"shown"]}],"subPath":[0,"entries",1],"data":{"shown":null}},{"id":"0","errors":[{"message":"detail failed","path":["shelves",1,"entries",0,"shown"]}],"subPath":[1,"entries",0],"data":{"shown":null}}],"completed":[{"id":"0"}],"hasNext":false}
            """]);
    }

    [Fact]
    public async Task Execute_Should_FillOnlyVisitedTargets_When_LookupsShareIdsAcrossSparseLists()
    {
        // arrange
        string?[]?[] groups = [["one", null, "two"], null, [], ["two", "one"]];

        // act
        var (payloads, lookedUpIds) = await ExecuteAsync(groups, []);

        // assert
        Assert.Equal(new[] { "one", "two" }, lookedUpIds);
        payloads.MatchInlineSnapshots([
            """
            {"data":{"shelves":[{"entries":[{"key":"one"},null,{"key":"two"}]},null,{"entries":[]},{"entries":[{"key":"two"},{"key":"one"}]}]},"pending":[{"id":"0","path":["shelves"]}],"hasNext":true}
            """,
            """
            {"incremental":[{"id":"0","subPath":[0,"entries",0],"data":{"shown":"one"}},{"id":"0","subPath":[0,"entries",2],"data":{"shown":"two"}},{"id":"0","subPath":[3,"entries",0],"data":{"shown":"two"}},{"id":"0","subPath":[3,"entries",1],"data":{"shown":"one"}}],"completed":[{"id":"0"}],"hasNext":false}
            """]);
    }

    private async Task<(List<string> Payloads, string[] LookedUpIds)> ExecuteAsync(
        string?[]?[] groups,
        string[] failedIds)
    {
        const string primarySchema = """
            type Query { groups: [Group]! }
            type Group { products: [Product]! }
            type Product @key(fields: "id") { id: ID! }
            """;
        const string detailSchema = """
            type Query { productById(id: ID!): Product @lookup }
            type Product @key(fields: "id") { id: ID! optional: String }
            """;
        var lookedUpIds = new ConcurrentQueue<string>();
        using var primary = CreateSourceSchema("a", builder => builder
            .AddDocumentFromString(primarySchema.Replace(" @key(fields: \"id\")", "", StringComparison.Ordinal))
            .AddResolver("Query", "groups", () => groups)
            .AddResolver("Group", "products", c => c.Parent<string?[]>())
            .AddResolver("Product", "id", c => c.Parent<string>()));
        using var detail = CreateSourceSchema("b", builder => builder
            .AddDocumentFromString(detailSchema
                .Replace(" @key(fields: \"id\")", "", StringComparison.Ordinal)
                .Replace(" @lookup", "", StringComparison.Ordinal))
            .AddResolver("Query", "productById", c =>
            {
                var id = c.ArgumentValue<string>("id");
                lookedUpIds.Enqueue(id);
                return id;
            })
            .AddResolver("Product", "id", c => c.Parent<string>())
            .AddResolver("Product", "optional", c =>
            {
                var id = c.Parent<string>();
                return failedIds.Contains(id, StringComparer.Ordinal) ? throw new GraphQLException("detail failed") : id;
            }));
        var services = new ServiceCollection();
        services.AddHttpClient("a").ConfigurePrimaryHttpMessageHandler(primary.CreateHandler);
        services.AddHttpClient("b").ConfigurePrimaryHttpMessageHandler(detail.CreateHandler);
        services.AddGraphQLGateway()
            .AddHttpClientConfiguration("a", new Uri("http://localhost/graphql"))
            .AddHttpClientConfiguration("b", new Uri("http://localhost/graphql"))
            .AddInMemoryConfiguration(ComposeSchemaDocument(defaultListSize: 3, primarySchema, detailSchema));

        var cancellationToken = TestContext.Current.CancellationToken;
        var executor = await services.BuildGatewayAsync(cancellationToken);
        await using var result = await executor.ExecuteAsync(CreateRequest(Query).Build(), cancellationToken);
        var payloads = new List<string>();
        await foreach (var payload in result.ExpectResponseStream().ReadResultsAsync().WithCancellation(cancellationToken))
        {
            var json = JsonSerializer.Serialize(JsonElement.Parse(payload.ToJson()));
            TestContext.Current.TestOutputHelper!.WriteLine(json);
            payloads.Add(json);
        }

        return (payloads, lookedUpIds.Order(StringComparer.Ordinal).ToArray());
    }
}
