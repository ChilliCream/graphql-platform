using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.WideningEqualCost;

[Trait("Category", "Conformance")]
public sealed class WideningEqualCostTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@shareable"])

        type Query {
          rows: [Row]
        }

        type Row {
          product: Product
        }

        type Product @key(fields: "sku") {
          sku: ID!
          name: String
          id: ID! @shareable
        }
        """;

    private const string IdentitySdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@shareable"])

        type Product @key(fields: "sku") {
          sku: ID!
          id: ID! @shareable
          verified: Boolean
        }
        """;

    private const string ShippingSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@external", "@requires"])

        type Product @key(fields: "sku") {
          sku: ID!
          id: ID! @external
          estimate: Int @requires(fields: "id")
        }
        """;

    private const string CatalogReply =
        """
        {"errors":[{"message":"id unavailable for product B","locations":[{"line":1,"column":55}],"path":["rows",1,"product","id"],"extensions":{"code":"ID_UNAVAILABLE"}}],"data":{"rows":[{"product":{"sku":"A","name":"Amber","id":"id-A"}},{"product":null},{"product":{"sku":"C","name":"Coral","id":"id-C"}}]}}
        """;

    private const string IdentityReply =
        """
        {"data":{"_entities":[{"verified":true},{"verified":false}]}}
        """;

    [Fact]
    public async Task PublicId_Should_ReportErrorAtFailedField_When_CatalogNulledTheProduct()
    {
        // arrange
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(CatalogReply))),
            ("identity", () => ScriptedSubgraph.BuildAsync(
                "identity",
                IdentitySdl,
                _ => ScriptedReply.Json(IdentityReply))),
            ("shipping", () => ScriptedSubgraph.BuildAsync(
                "shipping",
                ShippingSdl,
                _ => ScriptedReply.Json("""{"data":{"_entities":[]}}"""))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query PublicId { rows { product { sku name id verified } } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "id unavailable for product B",
                  "path": [
                    "rows",
                    1,
                    "product",
                    "id"
                  ],
                  "extensions": {
                    "code": "ID_UNAVAILABLE"
                  }
                }
              ],
              "data": {
                "rows": [
                  {
                    "product": {
                      "sku": "A",
                      "name": "Amber",
                      "id": "id-A",
                      "verified": true
                    }
                  },
                  {
                    "product": null
                  },
                  {
                    "product": {
                      "sku": "C",
                      "name": "Coral",
                      "id": "id-C",
                      "verified": false
                    }
                  }
                ]
              }
            }
            """);
    }
}
