using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.AliasedEntitiesFailure;

[Trait("Category", "Conformance")]
public sealed class AliasedEntitiesFailureTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          products: [Product]
          featured: [Product]
        }

        type Product @key(fields: "sku") {
          sku: ID!
          name: String
        }
        """;

    private const string PricingSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Product @key(fields: "sku") {
          sku: ID!
          price: Int
        }
        """;

    [Fact]
    public async Task TwoPopulations_Should_ReportErrorAtEachSuppliedPrice_When_EntitiesRequestFails()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"products":[{"sku":"A","name":"Amber"},{"sku":"B","name":"Blue"},{"sku":"C","name":"Coral"}],"featured":[{"sku":"A","name":"Amber"},{"sku":"C","name":"Coral"}]}}
            """;

        const string pricingReply =
            """
            {"errors":[{"message":"pricing has no record for B","locations":[{"line":1,"column":37}],"path":["_entities"],"extensions":{"code":"RECORD_UNAVAILABLE"}}],"data":null}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query TwoPopulations { products { sku name price } featured { sku name price } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "pricing has no record for B",
                  "path": [
                    "featured",
                    0,
                    "price"
                  ],
                  "extensions": {
                    "code": "RECORD_UNAVAILABLE"
                  }
                },
                {
                  "message": "pricing has no record for B",
                  "path": [
                    "featured",
                    1,
                    "price"
                  ],
                  "extensions": {
                    "code": "RECORD_UNAVAILABLE"
                  }
                },
                {
                  "message": "pricing has no record for B",
                  "path": [
                    "products",
                    0,
                    "price"
                  ],
                  "extensions": {
                    "code": "RECORD_UNAVAILABLE"
                  }
                },
                {
                  "message": "pricing has no record for B",
                  "path": [
                    "products",
                    1,
                    "price"
                  ],
                  "extensions": {
                    "code": "RECORD_UNAVAILABLE"
                  }
                },
                {
                  "message": "pricing has no record for B",
                  "path": [
                    "products",
                    2,
                    "price"
                  ],
                  "extensions": {
                    "code": "RECORD_UNAVAILABLE"
                  }
                }
              ],
              "data": {
                "products": [
                  {
                    "sku": "A",
                    "name": "Amber",
                    "price": null
                  },
                  {
                    "sku": "B",
                    "name": "Blue",
                    "price": null
                  },
                  {
                    "sku": "C",
                    "name": "Coral",
                    "price": null
                  }
                ],
                "featured": [
                  {
                    "sku": "A",
                    "name": "Amber",
                    "price": null
                  },
                  {
                    "sku": "C",
                    "name": "Coral",
                    "price": null
                  }
                ]
              }
            }
            """);
    }
}
