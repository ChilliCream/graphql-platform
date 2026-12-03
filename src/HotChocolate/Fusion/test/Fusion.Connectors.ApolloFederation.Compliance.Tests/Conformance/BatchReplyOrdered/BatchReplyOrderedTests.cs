using System.Text;
using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.BatchReplyOrdered;

[Trait("Category", "Conformance")]
public sealed class BatchReplyOrderedTests
{
    private const string CatalogSdl =
        """
        type Query {
          products: [Product!]!
          productBySku(sku: ID!): Product @lookup @shareable
        }

        type Product @key(fields: "sku") {
          sku: ID!
          name: String!
        }
        """;

    private const string PricingSdl =
        """
        type Query {
          productBySku(sku: ID!): Product @lookup @shareable
        }

        type Product @key(fields: "sku") {
          sku: ID!
          ordered: Int
        }
        """;

    private const string RequestBatchSettings =
        """
        {
          "transports": {
            "http": {
              "capabilities": {
                "batching": {
                  "variableBatching": false,
                  "requestBatching": true
                }
              }
            }
          }
        }
        """;

    private const string CatalogReply =
        """
        {"data":{"products":[{"sku":"sku-A"},{"sku":"sku-B"},{"sku":"sku-C"}]}}
        """;

    private const string PricingReply =
        """
        [{"data":{"productBySku":{"ordered":10}}},{"data":{"productBySku":{"ordered":20}}},{"data":{"productBySku":{"ordered":30}}}]
        """;

    [Fact]
    public async Task Ordered_Should_MapEntriesByPosition_When_BatchReplyIsAnArray()
    {
        // arrange
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            capture: null,
            new Dictionary<string, string>
            {
                ["catalog"] = RequestBatchSettings,
                ["pricing"] = RequestBatchSettings
            },
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(CatalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => new ScriptedReply(
                    Encoding.UTF8.GetBytes(PricingReply),
                    "application/graphql-response+json; charset=utf-8",
                    200))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query Ordered { products { sku ordered } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "products": [
                  {
                    "sku": "sku-A",
                    "ordered": 10
                  },
                  {
                    "sku": "sku-B",
                    "ordered": 20
                  },
                  {
                    "sku": "sku-C",
                    "ordered": 30
                  }
                ]
              }
            }
            """);
    }
}
