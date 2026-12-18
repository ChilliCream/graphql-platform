using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.HiddenRowDocumentLimit;

[Trait("Category", "Conformance")]
public sealed class HiddenRowDocumentLimitTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        interface Node {
          id: ID!
        }

        type T001 implements Node @key(fields: "id") {
          id: ID!
        }

        type T002 implements Node @key(fields: "id") {
          id: ID!
        }

        type Query {
          node(id: ID!): Node
          alive: String
        }
        """;

    [Fact]
    public async Task DocumentLimit_Should_FetchNodeFromTheSource_When_GlobalObjectIdentificationIsDisabled()
    {
        // arrange
        const string reply =
            """
            {"data":{"node":{"__typename":"T001","id":"t001"},"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(reply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query DocumentLimit {
                      node(id: "t001") {
                        id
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
              "data": {
                "node": {
                  "id": "t001"
                },
                "alive": "yes"
              }
            }
            """);
    }
}
