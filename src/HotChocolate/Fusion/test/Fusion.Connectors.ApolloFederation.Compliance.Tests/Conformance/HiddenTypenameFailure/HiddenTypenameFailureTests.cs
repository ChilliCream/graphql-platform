using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.HiddenTypenameFailure;

[Trait("Category", "Conformance")]
public sealed class HiddenTypenameFailureTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        interface Item {
          id: ID!
        }

        type Visible implements Item @key(fields: "id") {
          id: ID!
        }

        type Other implements Item {
          id: ID!
        }

        type Slot {
          item: Item
        }

        type Query {
          slots: [Slot]
          visibles: [Visible]
          alive: String
        }
        """;

    private const string ExtraSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Visible @key(fields: "id") {
          id: ID!
          extra: String
        }
        """;

    [Fact]
    public async Task HiddenTypename_Should_NullOnlyTheItem_When_TypenameIsMissing()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"slots":[{"item":{"__typename":"Visible","id":"v1"}},{"item":{"id":"x1"}},{"item":{"__typename":"Visible","id":"v2"}}],"alive":"yes"}}
            """;

        const string extraReply =
            """
            {"data":{"_entities":[{"extra":"extra-v1"},{"extra":"extra-v2"}]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("extra", () => ScriptedSubgraph.BuildAsync(
                "extra",
                ExtraSdl,
                _ => ScriptedReply.Json(extraReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query HiddenTypename {
                      slots {
                        item {
                          id
                          ... on Visible {
                            extra
                          }
                        }
                      }
                      alive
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
                  "message": "Cannot resolve the runtime type of the abstract type 'Item'.",
                  "path": [
                    "slots",
                    1,
                    "item"
                  ]
                }
              ],
              "data": {
                "slots": [
                  {
                    "item": {
                      "id": "v1",
                      "extra": "extra-v1"
                    }
                  },
                  {
                    "item": null
                  },
                  {
                    "item": {
                      "id": "v2",
                      "extra": "extra-v2"
                    }
                  }
                ],
                "alive": "yes"
              }
            }
            """);
    }
}
