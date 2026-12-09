using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.WideningErasure;

[Trait("Category", "Conformance")]
public sealed class WideningErasureTests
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
        }
        """;

    private const string CatalogReply =
        """
        {"errors":[{"message":"id unavailable for product B","locations":[{"line":1,"column":54}],"path":["rows",1,"product","id"],"extensions":{"code":"ID_UNAVAILABLE"}}],"data":{"rows":[{"product":{"sku":"A","name":"Amber","id":"id-A"}},{"product":null},{"product":{"sku":"C","name":"Coral","id":"id-C"}}]}}
        """;

    [Fact]
    public async Task Widened_Should_ReportErrorAtFailedField_When_SourceNulledTheProduct()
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
                _ => ScriptedReply.Json("""{"data":{"_entities":[]}}"""))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query Widened { rows { product { sku name id } } }")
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
                      "id": "id-A"
                    }
                  },
                  {
                    "product": null
                  },
                  {
                    "product": {
                      "sku": "C",
                      "name": "Coral",
                      "id": "id-C"
                    }
                  }
                ]
              }
            }
            """);
    }
}
