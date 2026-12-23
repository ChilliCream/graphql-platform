using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.EntitiesFieldError;

[Trait("Category", "Conformance")]
public sealed class EntitiesFieldErrorTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          products: [Product]
          product(sku: ID!): Product
        }

        type Product @key(fields: "sku") {
          sku: ID!
          name: String
        }
        """;

    private const string InventorySdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Product @key(fields: "sku") {
          sku: ID!
          stock: Int
        }
        """;

    private const string PricingSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Product @key(fields: "sku") {
          sku: ID!
          price: Int
          currency: String
        }
        """;

    [Fact]
    public async Task FieldError_Should_ReportErrorAtEachSuppliedField_When_EntitiesRequestFails()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"products":[{"sku":"A","name":"Amber"},{"sku":"B","name":"Blue"},{"sku":"C","name":"Coral"}]}}
            """;

        const string inventoryReply =
            """
            {"data":{"_entities":[{"stock":7},{"stock":0},{"stock":12}]}}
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
            ("inventory", () => ScriptedSubgraph.BuildAsync(
                "inventory",
                InventorySdl,
                _ => ScriptedReply.Json(inventoryReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query FieldError { products { sku name stock price currency } }")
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
                    "products",
                    0,
                    "currency"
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
                    "currency"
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
                    "currency"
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
                    "stock": 7,
                    "price": null,
                    "currency": null
                  },
                  {
                    "sku": "B",
                    "name": "Blue",
                    "stock": 0,
                    "price": null,
                    "currency": null
                  },
                  {
                    "sku": "C",
                    "name": "Coral",
                    "stock": 12,
                    "price": null,
                    "currency": null
                  }
                ]
              }
            }
            """);
    }
}
