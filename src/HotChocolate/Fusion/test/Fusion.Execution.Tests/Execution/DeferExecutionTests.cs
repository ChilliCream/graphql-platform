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
            type Query {
                productById(id: ID!): Product @lookup @internal
            }

            type Product @key(fields: "id") {
                id: ID!
                productSku: String!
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
            .AddDocumentFromString(schemaB)
            .AddResolver("Query", "productById", context => context.ArgumentValue<string>("id"))
            .AddResolver("Product", "id", context => context.Parent<string>())
            .AddResolver("Product", "productSku", context => $"BOOT-{context.Parent<string>()}"));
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

        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = services.BuildServiceProvider();
        var executor = await provider.GetRequiredService<FusionRequestExecutorManager>()
            .GetExecutorAsync(cancellationToken: cancellationToken);

        // act
        await using var result = await executor.ExecuteAsync(
            """
            query {
                product(id: "1") {
                    name
                    ... @defer {
                        reviews
                    }
                }
            }
            """,
            cancellationToken);
        var payloads = new List<string>();

        await foreach (var payload in result.ExpectResponseStream().ReadResultsAsync().WithCancellation(cancellationToken))
        {
            await using var response = payload;
            payloads.Add(response.ToJson());
        }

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
}
