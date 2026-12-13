using System.Text.Json;
using HotChocolate.Execution;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion.Execution;

public sealed class DeferExecutionTests : FusionTestBase
{
    [Fact]
    public async Task ExecuteAsync_Should_DeliverDeferredReviews_When_RequirementNeedsParentScopeLookup()
    {
        // arrange
        const string query =
            """
            query {
                product(id: "1") {
                    name
                    ... @defer {
                        reviews
                    }
                }
            }
            """;

        // act
        var payloads = await ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        payloads.MatchInlineSnapshots(
        [
            """
            {
              "data": {
                "product": {
                  "name": "Boot"
                }
              },
              "pending": [
                {
                  "id": "0",
                  "path": [
                    "product"
                  ]
                }
              ],
              "hasNext": true
            }
            """,
            """
            {
              "incremental": [
                {
                  "id": "0",
                  "data": {
                    "reviews": [
                      "Review for BOOT-1"
                    ]
                  }
                }
              ],
              "completed": [
                {
                  "id": "0"
                }
              ],
              "hasNext": false
            }
            """
        ]);
    }

    [Fact]
    public async Task ExecuteAsync_Should_DeliverDeferredReviews_When_AliasedSiblingPrecedesTarget()
    {
        // arrange
        const string query =
            """
            query {
                a: product(id: "2") { id }
                product(id: "1") {
                    name
                    ... @defer {
                        reviews
                    }
                }
            }
            """;

        // act
        var payloads = await ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(2, payloads.Count);
        using var initial = JsonDocument.Parse(payloads[0]);
        var pending = Assert.Single(initial.RootElement.GetProperty("pending").EnumerateArray());
        Assert.Equal(new[] { "product" }, pending.GetProperty("path").EnumerateArray().Select(segment => segment.GetString()));

        using var subsequent = JsonDocument.Parse(payloads[1]);
        var patch = Assert.Single(subsequent.RootElement.GetProperty("incremental").EnumerateArray());
        var reviews = patch.GetProperty("data").GetProperty("reviews");
        Assert.Equal(new[] { "Review for BOOT-1" }, reviews.EnumerateArray().Select(review => review.GetString()));
    }

    [Fact]
    public async Task ExecuteAsync_Should_DeliverDeferredReviews_When_ContextHasDistinctParentProvider()
    {
        // arrange
        const string query =
            """
            query {
                currency
                product(id: "1") {
                    name
                    ... @defer {
                        localizedReviews
                    }
                }
            }
            """;

        // act
        var payloads = await ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(2, payloads.Count);
        using var initial = JsonDocument.Parse(payloads[0]);
        Assert.Equal("EUR", initial.RootElement.GetProperty("data").GetProperty("currency").GetString());

        using var subsequent = JsonDocument.Parse(payloads[1]);
        var patch = Assert.Single(subsequent.RootElement.GetProperty("incremental").EnumerateArray());
        Assert.Equal("Review for EUR-1", patch.GetProperty("data").GetProperty("localizedReviews").GetString());
    }

    private async Task<List<string>> ExecuteAsync(string query, CancellationToken cancellationToken)
    {
        const string schemaA =
            """
            type Query {
                product(id: ID!): Product @lookup
            }

            type Product @key(fields: "id") {
                id: ID!
                name: String!
            }
            """;
        const string schemaB =
            """
            type Query @context(name: "market") {
                currency: String!
                productById(id: ID!): Product @lookup @internal
            }

            type Product @key(fields: "id") {
                id: ID!
                productSku: String!
                localizedReviews(currency: String! @require(field: "$market.currency")): String!
            }
            """;
        const string schemaC =
            """
            type Query {
                productById(id: ID!): Product @lookup @internal
            }

            type Product @key(fields: "id") {
                id: ID!
                reviews(productSku: String! @require(field: "productSku")): [String!]!
            }
            """;

        using var sourceA = CreateSourceSchema("a", builder => builder
            .AddSourceSchemaDefaults()
            .AddType<Lookup>()
            .AddType<EntityKey>()
            .AddDocumentFromString(schemaA)
            .AddResolver("Query", "product", async context =>
            {
                await Task.Yield();
                return context.ArgumentValue<string>("id");
            })
            .AddResolver("Product", "id", context => context.Parent<string>())
            .AddResolver("Product", "name", _ => "Boot"));
        using var sourceB = CreateSourceSchema("b", builder => builder
            .AddSourceSchemaDefaults()
            .AddType<Lookup>()
            .AddType<EntityKey>()
            .AddType<HotChocolate.Types.Composite.Internal>()
            .AddType<Require>()
            .AddType<Context>()
            .AddDocumentFromString(schemaB)
            .AddResolver("Query", "currency", _ => "EUR")
            .AddResolver("Query", "productById", context => context.ArgumentValue<string>("id"))
            .AddResolver("Product", "id", context => context.Parent<string>())
            .AddResolver("Product", "productSku", context => $"BOOT-{context.Parent<string>()}")
            .AddResolver("Product", "localizedReviews", context =>
                $"Review for {context.ArgumentValue<string>("currency")}-{context.Parent<string>()}"));
        using var sourceC = CreateSourceSchema("c", builder => builder
            .AddSourceSchemaDefaults()
            .AddType<Lookup>()
            .AddType<EntityKey>()
            .AddType<HotChocolate.Types.Composite.Internal>()
            .AddType<Require>()
            .AddDocumentFromString(schemaC)
            .AddResolver("Query", "productById", context => context.ArgumentValue<string>("id"))
            .AddResolver("Product", "id", context => context.Parent<string>())
            .AddResolver("Product", "reviews", context =>
                new[] { $"Review for {context.ArgumentValue<string>("productSku")}" }));

        var services = new ServiceCollection();
        services.AddHttpClient("a").ConfigurePrimaryHttpMessageHandler(sourceA.CreateHandler);
        services.AddHttpClient("b").ConfigurePrimaryHttpMessageHandler(sourceB.CreateHandler);
        services.AddHttpClient("c").ConfigurePrimaryHttpMessageHandler(sourceC.CreateHandler);

        var endpoint = new Uri("http://localhost/graphql");
        services.AddGraphQLGateway()
            .AddInMemoryConfiguration(ComposeSchemaDocument(schemaA, schemaB, schemaC))
            .AddHttpClientConfiguration("a", endpoint)
            .AddHttpClientConfiguration("b", endpoint)
            .AddHttpClientConfiguration("c", endpoint);

        await using var provider = services.BuildServiceProvider();
        var executor = await provider.GetRequiredService<FusionRequestExecutorManager>()
            .GetExecutorAsync(cancellationToken: cancellationToken);

        await using var result = await executor.ExecuteAsync(
            query,
            cancellationToken);
        var payloads = new List<string>();

        await foreach (var payload in result.ExpectResponseStream().ReadResultsAsync().WithCancellation(cancellationToken))
        {
            await using var response = payload;
            payloads.Add(response.ToJson());
        }

        return payloads;
    }
}
