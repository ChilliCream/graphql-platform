using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.UnexplainedNullData;

[Trait("Category", "Conformance")]
public sealed class UnexplainedNullDataTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          shelf(case: String!): Shelf
          shelfStrict(case: String!): Shelf!
          note(case: String!): Note
        }

        type Shelf @key(fields: "id") {
          id: ID!
          label: String
        }

        type Note {
          text: String
        }
        """;

    private const string InventorySdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Shelf @key(fields: "id") {
          id: ID!
          stock: Int
        }
        """;

    private const string LedgerSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          total(account: ID!): Int
        }

        type Mutation {
          post(account: ID!, amount: Int!, memo: String): Posting
          postStrict(account: ID!, amount: Int!, memo: String): Posting!
        }

        type Posting {
          total: Int
        }
        """;

    private const string JournalSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Mutation {
          record(account: ID!): Receipt
        }

        type Receipt {
          seen: Int
        }
        """;

    [Fact]
    public async Task EntitiesElement_Should_ReportErrorAtSuppliedField_When_EntitiesRequestFailsAtEntry()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"shelf":{"id":"entities-element","label":"Label entities-element"}}}
            """;

        const string inventoryReply =
            """
            {"data":null,"errors":[{"message":"inventory lost the batch","path":["_entities",0],"extensions":{"code":"LOST_BATCH"}}]}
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
            ("ledger", () => ScriptedSubgraph.BuildAsync(
                "ledger",
                LedgerSdl,
                _ => ScriptedReply.Json("""{"data":null}"""))),
            ("journal", () => ScriptedSubgraph.BuildAsync(
                "journal",
                JournalSdl,
                _ => ScriptedReply.Json("""{"data":null}"""))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query EntitiesElement { shelf(case: \"entities-element\") { id label stock } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "inventory lost the batch",
                  "path": [
                    "shelf",
                    "stock"
                  ],
                  "extensions": {
                    "code": "LOST_BATCH"
                  }
                }
              ],
              "data": {
                "shelf": {
                  "id": "entities-element",
                  "label": "Label entities-element",
                  "stock": null
                }
              }
            }
            """);
    }

    [Fact]
    public async Task EntitiesElement_Should_ReportOneErrorAtTheField_When_ReplyAlsoLocatesAnErrorBeneathTheEntry()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"shelf":{"id":"entities-element","label":"Label entities-element"}}}
            """;

        const string inventoryReply =
            """
            {"data":null,"errors":[{"message":"entry failed","path":["_entities",0]},{"message":"field failed","path":["_entities",0,"stock"]}]}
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
            ("ledger", () => ScriptedSubgraph.BuildAsync(
                "ledger",
                LedgerSdl,
                _ => ScriptedReply.Json("""{"data":null}"""))),
            ("journal", () => ScriptedSubgraph.BuildAsync(
                "journal",
                JournalSdl,
                _ => ScriptedReply.Json("""{"data":null}"""))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query EntitiesElement { shelf(case: \"entities-element\") { id label stock } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "entry failed",
                  "path": [
                    "shelf",
                    "stock"
                  ]
                }
              ],
              "data": {
                "shelf": {
                  "id": "entities-element",
                  "label": "Label entities-element",
                  "stock": null
                }
              }
            }
            """);
    }

    [Fact]
    public async Task EntitiesWhole_Should_ReportErrorAtSuppliedField_When_EntitiesRequestFailsAtEntitiesField()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"shelf":{"id":"entities-whole","label":"Label entities-whole"}}}
            """;

        const string inventoryReply =
            """
            {"data":null,"errors":[{"message":"inventory lost the batch","path":["_entities"],"extensions":{"code":"LOST_BATCH"}}]}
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
            ("ledger", () => ScriptedSubgraph.BuildAsync(
                "ledger",
                LedgerSdl,
                _ => ScriptedReply.Json("""{"data":null}"""))),
            ("journal", () => ScriptedSubgraph.BuildAsync(
                "journal",
                JournalSdl,
                _ => ScriptedReply.Json("""{"data":null}"""))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query EntitiesWhole { shelf(case: \"entities-whole\") { id label stock } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "inventory lost the batch",
                  "path": [
                    "shelf",
                    "stock"
                  ],
                  "extensions": {
                    "code": "LOST_BATCH"
                  }
                }
              ],
              "data": {
                "shelf": {
                  "id": "entities-whole",
                  "label": "Label entities-whole",
                  "stock": null
                }
              }
            }
            """);
    }

    [Fact]
    public async Task RootStrictNullableBeneath_Should_ReportBothRoots_When_ReplyHasNoUsablePayload()
    {
        // arrange
        const string catalogReply =
            """
            {"data":null,"errors":[{"message":"catalog lost the batch","path":["shelfStrict","label"],"extensions":{"code":"LOST_BATCH"}}]}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("inventory", () => ScriptedSubgraph.BuildAsync(
                "inventory",
                InventorySdl,
                _ => ScriptedReply.Json("""{"data":null}"""))),
            ("ledger", () => ScriptedSubgraph.BuildAsync(
                "ledger",
                LedgerSdl,
                _ => ScriptedReply.Json("""{"data":null}"""))),
            ("journal", () => ScriptedSubgraph.BuildAsync(
                "journal",
                JournalSdl,
                _ => ScriptedReply.Json("""{"data":null}"""))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query RootStrictNullableBeneath {
                      shelfStrict(case: "root-strict-nullable-beneath") {
                        id
                        label
                      }
                      note(case: "root-strict-nullable-beneath") {
                        text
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
                  "message": "catalog lost the batch",
                  "path": [
                    "note"
                  ],
                  "extensions": {
                    "code": "LOST_BATCH"
                  }
                },
                {
                  "message": "catalog lost the batch",
                  "path": [
                    "shelfStrict"
                  ],
                  "extensions": {
                    "code": "LOST_BATCH"
                  }
                }
              ],
              "data": null
            }
            """);
    }
}
