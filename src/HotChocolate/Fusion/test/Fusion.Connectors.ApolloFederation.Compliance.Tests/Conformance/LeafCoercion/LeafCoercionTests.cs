using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.LeafCoercion;

[Trait("Category", "Conformance")]
public sealed class LeafCoercionTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          listNotList: Reading
          alive: String
        }

        type Reading @key(fields: "id") {
          id: ID!
          label: String
          counts: [Int]
          names: [String]
          namesStrict: [String!]
          strict: Strict
        }

        type Strict {
          names: [String]!
        }
        """;

    private const string PricingSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Reading @key(fields: "id") {
          id: ID!
          price: Int
        }
        """;

    [Fact]
    public async Task ListNotList_Should_NullEachPosition_When_SourceReturnsScalarForList()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"listNotList":{"label":"listNotList","counts":5,"names":"solo","namesStrict":"solo","strict":{"names":"solo"}},"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json("""{"data":{"_entities":[]}}"""))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query ListNotList {
                      listNotList {
                        label
                        counts
                        names
                        namesStrict
                        strict {
                          names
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
                  "message": "The source schema returned a value that is not valid for the type '[Int]'.",
                  "path": [
                    "listNotList",
                    "counts"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type '[String]'.",
                  "path": [
                    "listNotList",
                    "names"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type '[String!]'.",
                  "path": [
                    "listNotList",
                    "namesStrict"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type '[String]!'.",
                  "path": [
                    "listNotList",
                    "strict",
                    "names"
                  ]
                }
              ],
              "data": {
                "listNotList": {
                  "label": "listNotList",
                  "counts": null,
                  "names": null,
                  "namesStrict": null,
                  "strict": null
                },
                "alive": "yes"
              }
            }
            """);
    }
}
