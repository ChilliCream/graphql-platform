using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.BatchReplyFaults;

[Trait("Category", "Conformance")]
public sealed class BatchReplyFaultsTests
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
          reordered: Int
          badIndex: Int
          missingIndex: Int
          dropped: Int
          duplicated: Int
          brokenOff: Int
        }
        """;

    private const string CatalogReply =
        """
        {"data":{"products":[{"sku":"sku-A"},{"sku":"sku-B"},{"sku":"sku-C"}]}}
        """;

    private static readonly JsonSerializerOptions s_indented = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true
    };

    [Fact]
    public async Task BadIndex_Should_RefuseTheWholeBatch_When_AnEntryNamesAnIndexNoElementHas()
    {
        // arrange
        await using var gateway = await ComposeAsync(
            """
            {"variableIndex":0,"data":{"productBySku":{"badIndex":10}}}
            {"variableIndex":8,"data":{"productBySku":{"badIndex":20}}}
            {"variableIndex":2,"data":{"productBySku":{"badIndex":30}}}

            """);

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query BadIndex { products { sku badIndex } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        WithoutStackTraces(result).MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "products",
                    0,
                    "badIndex"
                  ],
                  "extensions": {
                    "exception": {
                      "message": "The batch response contains an out-of-range variableIndex '8'."
                    }
                  }
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "products",
                    1,
                    "badIndex"
                  ],
                  "extensions": {
                    "exception": {
                      "message": "The batch response contains an out-of-range variableIndex '8'."
                    }
                  }
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "products",
                    2,
                    "badIndex"
                  ],
                  "extensions": {
                    "exception": {
                      "message": "The batch response contains an out-of-range variableIndex '8'."
                    }
                  }
                }
              ],
              "data": {
                "products": [
                  {
                    "sku": "sku-A",
                    "badIndex": null
                  },
                  {
                    "sku": "sku-B",
                    "badIndex": null
                  },
                  {
                    "sku": "sku-C",
                    "badIndex": null
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task MissingIndex_Should_RefuseTheWholeBatch_When_AnEntryNamesNoIndex()
    {
        // arrange
        await using var gateway = await ComposeAsync(
            """
            {"variableIndex":0,"data":{"productBySku":{"missingIndex":10}}}
            {"data":{"productBySku":{"missingIndex":20}}}
            {"variableIndex":2,"data":{"productBySku":{"missingIndex":30}}}

            """);

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query MissingIndex { products { sku missingIndex } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        WithoutStackTraces(result).MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "products",
                    0,
                    "missingIndex"
                  ],
                  "extensions": {
                    "exception": {
                      "message": "The batch response contains a result without a variableIndex."
                    }
                  }
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "products",
                    1,
                    "missingIndex"
                  ],
                  "extensions": {
                    "exception": {
                      "message": "The batch response contains a result without a variableIndex."
                    }
                  }
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "products",
                    2,
                    "missingIndex"
                  ],
                  "extensions": {
                    "exception": {
                      "message": "The batch response contains a result without a variableIndex."
                    }
                  }
                }
              ],
              "data": {
                "products": [
                  {
                    "sku": "sku-A",
                    "missingIndex": null
                  },
                  {
                    "sku": "sku-B",
                    "missingIndex": null
                  },
                  {
                    "sku": "sku-C",
                    "missingIndex": null
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task Duplicated_Should_RefuseTheWholeBatch_When_AnIndexIsAnsweredTwice()
    {
        // arrange
        await using var gateway = await ComposeAsync(
            """
            {"variableIndex":0,"data":{"productBySku":{"duplicated":10}}}
            {"variableIndex":1,"data":{"productBySku":{"duplicated":20}}}
            {"variableIndex":1,"data":{"productBySku":{"duplicated":120}}}
            {"variableIndex":2,"data":{"productBySku":{"duplicated":30}}}

            """);

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query Duplicated { products { sku duplicated } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        WithoutStackTraces(result).MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "products",
                    0,
                    "duplicated"
                  ],
                  "extensions": {
                    "exception": {
                      "message": "The batch response answers the variableIndex '1' more than once."
                    }
                  }
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "products",
                    1,
                    "duplicated"
                  ],
                  "extensions": {
                    "exception": {
                      "message": "The batch response answers the variableIndex '1' more than once."
                    }
                  }
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "products",
                    2,
                    "duplicated"
                  ],
                  "extensions": {
                    "exception": {
                      "message": "The batch response answers the variableIndex '1' more than once."
                    }
                  }
                }
              ],
              "data": {
                "products": [
                  {
                    "sku": "sku-A",
                    "duplicated": null
                  },
                  {
                    "sku": "sku-B",
                    "duplicated": null
                  },
                  {
                    "sku": "sku-C",
                    "duplicated": null
                  }
                ]
              }
            }
            """);
    }

    private static Task<FusionGateway> ComposeAsync(string pricingReply)
        => FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(CatalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => new ScriptedReply(Encoding.UTF8.GetBytes(pricingReply), "application/jsonl", 200))));

    private static string WithoutStackTraces(IExecutionResult result)
    {
        var json = JsonNode.Parse(result.ToJson())!;

        foreach (var error in json["errors"]!.AsArray())
        {
            error!["extensions"]!["exception"]!.AsObject().Remove("stackTrace");
        }

        return json.ToJsonString(s_indented);
    }
}
