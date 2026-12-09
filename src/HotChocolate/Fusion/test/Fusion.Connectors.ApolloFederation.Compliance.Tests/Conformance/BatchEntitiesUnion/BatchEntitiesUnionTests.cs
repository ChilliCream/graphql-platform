using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.BatchEntitiesUnion;

[Trait("Category", "Conformance")]
public sealed class BatchEntitiesUnionTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          products: [Product]
          featured: [Product]
          repeated: [Product]
          related: [Product]
          left: [Product]
          right: [Product]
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
    public async Task UnionFailure_Should_ReportErrorAtEachSuppliedPrice_When_EntitiesRequestFails()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"products":[{"sku":"sku-A","name":"Amber"},{"sku":"sku-B","name":"Blue"}],"featured":[{"sku":"sku-C","name":"Coral"}]}}
            """;

        const string pricingReply =
            """
            {"errors":[{"message":"pricing has no record for sku-B","locations":[{"line":1,"column":37}],"path":["_entities"],"extensions":{"code":"RECORD_UNAVAILABLE"}}],"data":null}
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
                .SetDocument("query UnionFailure { products { sku name price } featured { sku name price } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "pricing has no record for sku-B",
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
                  "message": "pricing has no record for sku-B",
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
                  "message": "pricing has no record for sku-B",
                  "path": [
                    "products",
                    1,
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
                    "sku": "sku-A",
                    "name": "Amber",
                    "price": null
                  },
                  {
                    "sku": "sku-B",
                    "name": "Blue",
                    "price": null
                  }
                ],
                "featured": [
                  {
                    "sku": "sku-C",
                    "name": "Coral",
                    "price": null
                  }
                ]
              }
            }
            """);
    }
}
