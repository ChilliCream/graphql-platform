using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.ConditionedVariableNull;

[Trait("Category", "Conformance")]
public sealed class ConditionedVariableNullTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          shop: Shop
          products: [Product]
        }

        type Shop {
          name: String
          motto: String
        }

        type Product @key(fields: "id") {
          id: ID!
          name: String
        }
        """;

    private const string ReviewsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Product @key(fields: "id") {
          id: ID!
          summary: Summary
        }

        type Summary {
          stars: Int
          text: String
        }
        """;

    private const string ProductsReply =
        """
        {"data":{"products":[{"id":"P1"},{"id":"P2"},{"id":"P3"}]}}
        """;

    private const string SummaryStarsReply =
        """
        {"data":{"_entities":[{"summary":{"stars":4}},{"summary":null},{"summary":{"stars":2}}]}}
        """;

    [Fact]
    public async Task FieldInclude_Should_ExcludeTheField_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query FieldInclude($v: Boolean = true) {
              shop {
                name @include(if: $v)
                motto
              }
            }
            """;

        await using var gateway = await ComposeAsync(
            """
            {"data":{"shop":{"motto":"Fresh"}}}
            """);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "shop": {
                  "motto": "Fresh"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task FieldSkip_Should_KeepTheField_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query FieldSkip($v: Boolean = true) {
              shop {
                name @skip(if: $v)
                motto
              }
            }
            """;

        await using var gateway = await ComposeAsync(
            """
            {"data":{"shop":{"motto":"Fresh","name":"Corner"}}}
            """);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "shop": {
                  "motto": "Fresh",
                  "name": "Corner"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task FragmentInclude_Should_ExcludeTheFragment_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query FragmentInclude($v: Boolean = true) {
              shop {
                ... @include(if: $v) {
                  name
                }
                motto
              }
            }
            """;

        await using var gateway = await ComposeAsync(
            """
            {"data":{"shop":{"motto":"Fresh"}}}
            """);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "shop": {
                  "motto": "Fresh"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task EntityInclude_Should_ExcludeTheEntityField_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query EntityInclude($v: Boolean = true) {
              products {
                id
                summary @include(if: $v) {
                  stars
                }
              }
            }
            """;

        await using var gateway = await ComposeAsync(ProductsReply, SummaryStarsReply);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "products": [
                  {
                    "id": "P1"
                  },
                  {
                    "id": "P2"
                  },
                  {
                    "id": "P3"
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task EntitySkip_Should_KeepTheEntityField_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query EntitySkip($v: Boolean = true) {
              products {
                id
                summary @skip(if: $v) {
                  stars
                }
              }
            }
            """;

        await using var gateway = await ComposeAsync(ProductsReply, SummaryStarsReply);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "products": [
                  {
                    "id": "P1",
                    "summary": {
                      "stars": 4
                    }
                  },
                  {
                    "id": "P2",
                    "summary": null
                  },
                  {
                    "id": "P3",
                    "summary": {
                      "stars": 2
                    }
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task EntityNested_Should_ExcludeTheNestedField_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query NestedEntity($v: Boolean = true) {
              products {
                id
                summary {
                  stars @include(if: $v)
                  text
                }
              }
            }
            """;

        await using var gateway = await ComposeAsync(
            ProductsReply,
            """
            {"data":{"_entities":[{"summary":{"text":"good"}},{"summary":null},{"summary":{"text":"fair"}}]}}
            """);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "products": [
                  {
                    "id": "P1",
                    "summary": {
                      "text": "good"
                    }
                  },
                  {
                    "id": "P2",
                    "summary": null
                  },
                  {
                    "id": "P3",
                    "summary": {
                      "text": "fair"
                    }
                  }
                ]
              }
            }
            """);
    }

    private static Task<FusionGateway> ComposeAsync(
        string catalogReply,
        string reviewsReply = """{"data":{"_entities":[]}}""")
        => FusionGatewayBuilder.ComposeAsync(
            (
                "catalog",
                () => ScriptedSubgraph.BuildAsync(
                    "catalog",
                    CatalogSdl,
                    _ => ScriptedReply.Json(catalogReply))),
            (
                "reviews",
                () => ScriptedSubgraph.BuildAsync(
                    "reviews",
                    ReviewsSdl,
                    _ => ScriptedReply.Json(reviewsReply))));

    private static async Task<IExecutionResult> ExecuteAsync(FusionGateway gateway, string document)
        => await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(document)
                .SetVariableValues(new Dictionary<string, object?> { ["v"] = null })
                .Build(),
            TestContext.Current.CancellationToken);
}
