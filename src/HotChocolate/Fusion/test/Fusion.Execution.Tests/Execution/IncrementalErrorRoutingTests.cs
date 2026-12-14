using System.Text.Json;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;
using static HotChocolate.Fusion.Policies.PolicyExecutionTestBase;

namespace HotChocolate.Fusion.Execution;

public sealed class IncrementalErrorRoutingTests : FusionTestBase
{
    private const string InitialList = """
        {"data":{"items":[{"key":"one"},{"key":"two"},{"key":"three"}]},"pending":[{"id":"0","path":["items"]}],"hasNext":true}
        """;

    [Fact]
    public async Task Execute_Should_RouteErrorToMatchingPatch_When_DeferredFieldIsNullable()
    {
        // arrange
        const string query = "{ items: products { key: id ... @defer { shown: optional } } }";

        // act
        var payloads = await ExecuteAsync(query, ["two"]);

        // assert
        payloads.MatchInlineSnapshots([
            InitialList,
            """
            {"incremental":[{"id":"0","subPath":[0],"data":{"shown":"one"}},{"id":"0","errors":[{"message":"detail failed","path":["items",1,"shown"]}],"subPath":[1],"data":{"shown":null}},{"id":"0","subPath":[2],"data":{"shown":"three"}}],"completed":[{"id":"0"}],"hasNext":false}
            """]);
    }

    [Fact]
    public async Task Execute_Should_RouteErrorToCompletion_When_DeferredTargetDidNotEmit()
    {
        // arrange
        const string query = "{ items: products { key: id ... @defer { shown: required } } }";

        // act
        var payloads = await ExecuteAsync(query, ["two"]);

        // assert
        payloads.MatchInlineSnapshots([
            InitialList,
            """
            {"incremental":[{"id":"0","subPath":[0],"data":{"shown":"one"}},{"id":"0","subPath":[2],"data":{"shown":"three"}}],"completed":[{"id":"0","errors":[{"message":"detail failed","path":["items",1,"shown"]}]}],"hasNext":false}
            """]);
    }

    [Fact]
    public async Task Execute_Should_RouteSameMessageIndependently_When_NestedTargetsHaveAliasedPaths()
    {
        // arrange
        const string query = """
            { shelves: groups { entries: products { key: id ... @defer { shown: localOptional } } } }
            """;

        // act
        var payloads = await ExecuteAsync(query, ["two", "three"]);

        // assert
        payloads.MatchInlineSnapshots([
            """
            {"data":{"shelves":[{"entries":[{"key":"one"},{"key":"two"}]},{"entries":[{"key":"three"}]}]},"pending":[{"id":"0","path":["shelves"]}],"hasNext":true}
            """,
            """
            {"incremental":[{"id":"0","subPath":[0,"entries",0],"data":{"shown":"one"}},{"id":"0","errors":[{"message":"detail failed","path":["shelves",0,"entries",1,"shown"]}],"subPath":[0,"entries",1],"data":{"shown":null}},{"id":"0","errors":[{"message":"detail failed","path":["shelves",1,"entries",0,"shown"]}],"subPath":[1,"entries",0],"data":{"shown":null}}],"completed":[{"id":"0"}],"hasNext":false}
            """]);
    }

    [Fact]
    public async Task Execute_Should_PreserveEachError_When_NoDeferredTargetsEmit()
    {
        // arrange
        const string query = "{ items: products { key: id ... @defer { shown: required } } }";

        // act
        var payloads = await ExecuteAsync(query, ["one", "two", "three"]);

        // assert
        payloads.MatchInlineSnapshots([
            InitialList,
            """
            {"completed":[{"id":"0","errors":[{"message":"detail failed","path":["items",0,"shown"]},{"message":"detail failed","path":["items",1,"shown"]},{"message":"detail failed","path":["items",2,"shown"]}]}],"hasNext":false}
            """]);
    }

    [Fact]
    public async Task Execute_Should_PreserveSuccessfulPayload_When_NoDeferredFieldsFail()
    {
        // arrange
        const string query = "{ items: products { key: id ... @defer { shown: required } } }";

        // act
        var payloads = await ExecuteAsync(query, []);

        // assert
        payloads.MatchInlineSnapshots([
            InitialList,
            """
            {"incremental":[{"id":"0","subPath":[0],"data":{"shown":"one"}},{"id":"0","subPath":[1],"data":{"shown":"two"}},{"id":"0","subPath":[2],"data":{"shown":"three"}}],"completed":[{"id":"0"}],"hasNext":false}
            """]);
    }

    [Fact]
    public async Task Execute_Should_RoutePathlessErrorToPatch_When_ThereIsOneNonListTarget()
    {
        // arrange
        const string query = """{ item: product(id: "two") { key: id ... @defer { shown: optional } } }""";

        // act
        var payloads = await ExecuteAsync(query, ["two"], removeErrorPath: true);

        // assert
        payloads.MatchInlineSnapshots([
            """
            {"data":{"item":{"key":"two"}},"pending":[{"id":"0","path":["item"]}],"hasNext":true}
            """,
            """
            {"incremental":[{"id":"0","errors":[{"message":"detail failed"}],"data":{"shown":null}}],"completed":[{"id":"0"}],"hasNext":false}
            """]);
    }

    [Fact]
    public async Task Execute_Should_RoutePathlessErrorToCompletion_When_ThereAreListTargets()
    {
        // arrange
        const string query = "{ items: products { key: id ... @defer { shown: optional } } }";

        // act
        var payloads = await ExecuteAsync(query, ["two"], removeErrorPath: true);

        // assert
        payloads.MatchInlineSnapshots([
            InitialList,
            """
            {"incremental":[{"id":"0","subPath":[0],"data":{"shown":"one"}},{"id":"0","subPath":[1],"data":{"shown":null}},{"id":"0","subPath":[2],"data":{"shown":"three"}}],"completed":[{"id":"0","errors":[{"message":"detail failed"}]}],"hasNext":false}
            """]);
    }

    [Fact]
    public async Task Execute_Should_RetainErrorUntilOwningGroupCompletes_When_PlansShareDeliveries()
    {
        // arrange
        const string query = """
            { items: products {
                key: id
                ... @defer(label: "first") { shown: required extra }
                ... @defer(label: "second") { shown: required }
            } }
            """;
        var releaseExtra = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // act
        var payloads = await ExecuteAsync(query, ["two"], releaseExtra: releaseExtra);

        // assert
        payloads.MatchInlineSnapshots([
            """
            {"data":{"items":[{"key":"one"},{"key":"two"},{"key":"three"}]},"pending":[{"id":"0","path":["items"],"label":"first"},{"id":"1","path":["items"],"label":"second"}],"hasNext":true}
            """,
            """
            {"incremental":[{"id":"0","subPath":[0],"data":{"shown":"one"}},{"id":"0","subPath":[2],"data":{"shown":"three"}}],"completed":[{"id":"1"}],"hasNext":true}
            """,
            """
            {"incremental":[{"id":"0","subPath":[0],"data":{"extra":"one"}},{"id":"0","subPath":[1],"data":{"extra":"two"}},{"id":"0","subPath":[2],"data":{"extra":"three"}}],"completed":[{"id":"0","errors":[{"message":"detail failed","path":["items",1,"shown"]}]}],"hasNext":false}
            """]);
    }

    private async Task<List<string>> ExecuteAsync(
        string query,
        string[] failedIds,
        bool removeErrorPath = false,
        TaskCompletionSource? releaseExtra = null)
    {
        const string primarySchema = """
            type Query { products: [Product]! product(id: ID!): Product groups: [Group!]! }
            type Group { products: [GroupProduct]! }
            type GroupProduct { id: ID! localOptional: String }
            type Product @key(fields: "id") { id: ID! }
            """;
        const string detailSchema = """
            type Query { productById(id: ID!): Product @lookup }
            type Product @key(fields: "id") { id: ID! optional: String required: String! extra: String }
            """;
        using var primary = CreateSourceSchema("a", builder => builder
            .AddDocumentFromString(primarySchema.Replace(" @key(fields: \"id\")", "", StringComparison.Ordinal))
            .AddResolver("Query", "products", () => new[] { "one", "two", "three" })
            .AddResolver("Query", "product", c => c.ArgumentValue<string>("id"))
            .AddResolver("Query", "groups", () => (string[][])[["one", "two"], ["three"]])
            .AddResolver("Group", "products", c => c.Parent<string[]>())
            .AddResolver("Product", "id", c => c.Parent<string>())
            .AddResolver("GroupProduct", "id", c => c.Parent<string>())
            .AddResolver("GroupProduct", "localOptional", c => Resolve(c.Parent<string>())));
        using var detail = CreateSourceSchema("b", builder => builder
            .AddDocumentFromString(detailSchema
                .Replace(" @key(fields: \"id\")", "", StringComparison.Ordinal)
                .Replace(" @lookup", "", StringComparison.Ordinal))
            .AddResolver("Query", "productById", c => c.ArgumentValue<string>("id"))
            .AddResolver("Product", "id", c => c.Parent<string>())
            .AddResolver("Product", "optional", c => Resolve(c.Parent<string>()))
            .AddResolver("Product", "required", c => Resolve(c.Parent<string>()))
            .AddResolver("Product", "extra", async c =>
            {
                if (releaseExtra is not null)
                {
                    await releaseExtra.Task.WaitAsync(c.RequestAborted);
                }

                return c.Parent<string>();
            }));
        var services = new ServiceCollection();
        services.AddHttpClient("a").ConfigurePrimaryHttpMessageHandler(primary.CreateHandler);
        services.AddHttpClient("b").ConfigurePrimaryHttpMessageHandler(detail.CreateHandler);
        var gateway = services.AddGraphQLGateway()
            .AddHttpClientConfiguration("a", new Uri("http://localhost/graphql"))
            .AddHttpClientConfiguration("b", new Uri("http://localhost/graphql"))
            .AddInMemoryConfiguration(ComposeSchemaDocument(defaultListSize: 3, primarySchema, detailSchema));
        if (removeErrorPath)
        {
            gateway.AddErrorFilter(error => ErrorBuilder.FromError(error).SetPath(null).Build());
        }

        var cancellationToken = TestContext.Current.CancellationToken;
        var executor = await services.BuildGatewayAsync(cancellationToken);
        await using var result = await executor.ExecuteAsync(CreateRequest(query).Build(), cancellationToken);
        var payloads = new List<string>();
        await foreach (var payload in result.ExpectResponseStream().ReadResultsAsync().WithCancellation(cancellationToken))
        {
            var json = JsonSerializer.Serialize(JsonElement.Parse(payload.ToJson()));
            TestContext.Current.TestOutputHelper!.WriteLine(json);
            payloads.Add(json);
            if (payloads.Count == 2)
            {
                releaseExtra?.TrySetResult();
            }
        }

        return payloads;

        string Resolve(string id)
            => failedIds.Contains(id, StringComparer.Ordinal) ? throw new GraphQLException("detail failed") : id;
    }
}
