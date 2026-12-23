using System.Text;
using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.BatchReplyMembers;

[Trait("Category", "Conformance")]
public sealed class BatchReplyMembersTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          products: [Product]
          offers: [Offer]
        }

        type Product @key(fields: "sku") {
          sku: ID!
          name: String
        }

        type Offer @key(fields: "id") {
          id: ID!
          title: String
        }
        """;

    private const string PricingSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Product @key(fields: "sku") {
          sku: ID!
          price: Int
        }

        type Offer @key(fields: "id") {
          id: ID!
          dataNull: Int
          noData: Int
          dataList: Int
          omitted: Int
          strayReport: Int
          strayMember: Int
          emptyPath: Int
          twice: Int
        }
        """;

    [Fact]
    public async Task NoData_Should_ReportErrorAtSuppliedField_When_BatchedReplyMemberHasNoData()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"products":[{"sku":"sku-A","name":"Amber"}],"offers":[{"id":"offer-2","title":"Summer"}]}}
            """;

        const string pricingReply =
            """
            {"requestIndex":0,"errors":[{"message":"pricing is busy","path":["_entities"],"extensions":{"code":"BUSY"}}]}
            {"requestIndex":1,"data":{"_entities":[{"price":10}]}}
            """;

        var settings = new Dictionary<string, string>
        {
            ["pricing"] =
                """
                {
                  "transports": {
                    "http": {
                      "capabilities": {
                        "batching": {
                          "variableBatching": false,
                          "requestBatching": true,
                          "aliasBatching": false
                        }
                      }
                    }
                  }
                }
                """
        };

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            capture: null,
            settings,
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => new ScriptedReply(Encoding.UTF8.GetBytes(pricingReply), "application/jsonl", 200))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query NoData { products { sku name price } offers { id title noData } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "pricing is busy",
                  "path": [
                    "offers",
                    0,
                    "noData"
                  ],
                  "extensions": {
                    "code": "BUSY"
                  }
                }
              ],
              "data": {
                "products": [
                  {
                    "sku": "sku-A",
                    "name": "Amber",
                    "price": 10
                  }
                ],
                "offers": [
                  {
                    "id": "offer-2",
                    "title": "Summer",
                    "noData": null
                  }
                ]
              }
            }
            """);
    }
}
