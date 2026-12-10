using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.ProgressiveOverrideInterface;

[Trait("Category", "Conformance")]
public sealed class ProgressiveOverrideInterfaceTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.7", import: ["@key", "@shareable"])

        type Query {
          listings: [Listing]
          flawed: [Listing]
          digest: Digest @shareable
          strained: Digest @shareable
        }

        interface Listing {
          id: ID!
          cost: Int
          tax: Int
        }

        type Lamp implements Listing @key(fields: "id") {
          id: ID!
          cost: Int
          tax: Int
        }

        type Rug implements Listing @key(fields: "id") {
          id: ID!
          cost: Int
          tax: Int
        }

        type Digest @shareable {
          latest: Int
          tally: Int
        }
        """;

    private const string PricingSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.7", import: ["@key", "@shareable", "@override"])

        type Query {
          digest: Digest @shareable
          strained: Digest @shareable
        }

        type Lamp @key(fields: "id") {
          id: ID!
          cost: Int @override(from: "catalog", label: "percent(100)")
          tax: Int @override(from: "catalog")
        }

        type Digest @shareable {
          latest: Int @override(from: "catalog", label: "percent(100)")
          tally: Int @override(from: "catalog", label: "percent(0)")
        }
        """;

    [Fact]
    public async Task MergedFailure_Should_ReportTheSourceErrorOnce_When_FieldIsSelectedTwice()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"flawed":[{"__typename":"Lamp","id":"A"},{"__typename":"Lamp","id":"B"},{"__typename":"Lamp","id":"C"},{"__typename":"Rug","id":"D","cost":40}]}}
            """;
        const string pricingReply =
            """
            {"errors":[{"message":"cost unavailable at pricing for listing C","locations":[{"line":1,"column":98}],"path":["_entities",2,"cost"],"extensions":{"code":"COST_UNAVAILABLE"}}],"data":{"_entities":[{"cost":10},{"cost":20},{"cost":null}]}}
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
                .SetDocument(
                    """
                    query MergedFailure {
                      flawed {
                        id
                        cost
                        ... on Lamp {
                          cost
                        }
                      }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "cost unavailable at pricing for listing C",
                  "path": [
                    "flawed",
                    2,
                    "cost"
                  ],
                  "extensions": {
                    "code": "COST_UNAVAILABLE"
                  }
                }
              ],
              "data": {
                "flawed": [
                  {
                    "id": "A",
                    "cost": 10
                  },
                  {
                    "id": "B",
                    "cost": 20
                  },
                  {
                    "id": "C",
                    "cost": null
                  },
                  {
                    "id": "D",
                    "cost": 40
                  }
                ]
              }
            }
            """);
    }
}
