using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.MemberSplitThree;

[Trait("Category", "Conformance")]
public sealed class MemberSplitThreeTests
{
    private const string SourceASdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@shareable"])

        type Query {
          node(id: ID!): Entry @shareable
          alive: String
        }

        interface Entry {
          id: ID!
        }

        type Account implements Entry {
          id: ID! @shareable
          username: String!
        }

        type Chat implements Entry {
          id: ID! @shareable
        }

        type Post implements Entry {
          id: ID! @shareable
        }
        """;

    private const string SourceBSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@shareable"])

        type Query {
          node(id: ID!): Entry @shareable
        }

        interface Entry {
          id: ID!
        }

        type Account implements Entry {
          id: ID! @shareable
        }

        type Chat implements Entry {
          id: ID! @shareable
          text: String!
        }

        type Post implements Entry {
          id: ID! @shareable
        }
        """;

    private const string SourceCSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@shareable"])

        type Query {
          node(id: ID!): Entry @shareable
        }

        interface Entry {
          id: ID!
        }

        type Account implements Entry {
          id: ID! @shareable
        }

        type Chat implements Entry {
          id: ID! @shareable
        }

        type Post implements Entry {
          id: ID! @shareable
          title: String!
        }
        """;

    [Theory]
    // 20-abc-two-agree: a and b name Account, c names Post
    [InlineData(
        "t1",
        """{"data":{"node":{"__typename":"Account","username":"user-t1"},"alive":"yes"}}""",
        """{"data":{"node":{"__typename":"Account"}}}""",
        """{"data":{"node":{"__typename":"Post","title":"title-t1"}}}""")]
    // 21-bac-two-agree: b and c name Chat, a names Account
    [InlineData(
        "t2",
        """{"data":{"node":{"__typename":"Account","username":"user-t2"},"alive":"yes"}}""",
        """{"data":{"node":{"__typename":"Chat","text":"text-t2"}}}""",
        """{"data":{"node":{"__typename":"Chat"}}}""")]
    // 22-bca-two-agree: a and c name Post, b names Chat
    [InlineData(
        "t3",
        """{"data":{"node":{"__typename":"Post"},"alive":"yes"}}""",
        """{"data":{"node":{"__typename":"Chat","text":"text-t3"}}}""",
        """{"data":{"node":{"__typename":"Post","title":"title-t3"}}}""")]
    // 23-acb-all-distinct: a, b and c name three different types
    [InlineData(
        "t4",
        """{"data":{"node":{"__typename":"Account","username":"user-t4"},"alive":"yes"}}""",
        """{"data":{"node":{"__typename":"Chat","text":"text-t4"}}}""",
        """{"data":{"node":{"__typename":"Post","title":"title-t4"}}}""")]
    // 24-cab-all-distinct: a, b and c name three different types
    [InlineData(
        "t5",
        """{"data":{"node":{"__typename":"Account","username":"user-t5"},"alive":"yes"}}""",
        """{"data":{"node":{"__typename":"Chat","text":"text-t5"}}}""",
        """{"data":{"node":{"__typename":"Post","title":"title-t5"}}}""")]
    // 25-cba-all-distinct: a, b and c name three different types
    [InlineData(
        "t6",
        """{"data":{"node":{"__typename":"Account","username":"user-t6"},"alive":"yes"}}""",
        """{"data":{"node":{"__typename":"Chat","text":"text-t6"}}}""",
        """{"data":{"node":{"__typename":"Post","title":"title-t6"}}}""")]
    public async Task Order_Should_NullTheNodeOnce_When_SourcesNameDifferentTypes(
        string id,
        string replyA,
        string replyB,
        string replyC)
    {
        // arrange
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("a", () => ScriptedSubgraph.BuildAsync("a", SourceASdl, _ => ScriptedReply.Json(replyA))),
            ("b", () => ScriptedSubgraph.BuildAsync("b", SourceBSdl, _ => ScriptedReply.Json(replyB))),
            ("c", () => ScriptedSubgraph.BuildAsync("c", SourceCSdl, _ => ScriptedReply.Json(replyC))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    $$"""
                    query Order {
                      node(id: "{{id}}") {
                        ... on Account {
                          username
                        }
                        ... on Chat {
                          text
                        }
                        ... on Post {
                          title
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
                  "message": "Cannot merge shared results with different runtime types.",
                  "path": [
                    "node"
                  ]
                }
              ],
              "data": {
                "node": null,
                "alive": "yes"
              }
            }
            """);
    }
}
