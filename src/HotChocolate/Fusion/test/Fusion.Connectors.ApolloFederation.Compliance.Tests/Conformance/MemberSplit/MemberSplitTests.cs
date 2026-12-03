using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.MemberSplit;

[Trait("Category", "Conformance")]
public sealed class MemberSplitTests
{
    private const string SourceASdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@shareable"])

        type Query {
          node(id: ID!): Entry @shareable
          nodes(ids: [ID!]!): [Entry] @shareable
          wrapper: Wrapper @shareable
          alive: String
        }

        type Wrapper @shareable {
          node(id: ID!): Entry!
        }

        interface Entry {
          id: ID!
        }

        type Account implements Entry {
          id: ID! @shareable
          email: String @shareable
          username: String!
        }

        type Chat implements Entry {
          id: ID! @shareable
        }
        """;

    private const string SourceBSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@shareable"])

        type Query {
          node(id: ID!): Entry @shareable
          nodes(ids: [ID!]!): [Entry] @shareable
          wrapper: Wrapper @shareable
        }

        type Wrapper @shareable {
          node(id: ID!): Entry!
        }

        interface Entry {
          id: ID!
        }

        type Account implements Entry {
          id: ID! @shareable
          email: String @shareable
        }

        type Chat implements Entry {
          id: ID! @shareable
          text: String!
        }
        """;

    [Fact]
    public async Task DifferentMembers_Should_NullTheNode_When_SourcesNameDifferentTypes()
    {
        // arrange
        const string replyA =
            """
            {"data":{"node":{"__typename":"Account","username":"xavier"},"alive":"yes"}}
            """;

        const string replyB =
            """
            {"data":{"node":{"__typename":"Chat","text":"x-ray"}}}
            """;

        await using var gateway = await ComposeAsync(replyA, replyB);

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query DifferentMembers {
                      node(id: "x2") {
                        ... on Account {
                          username
                        }
                        ... on Chat {
                          text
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

    [Fact]
    public async Task WrapperDifferentMembers_Should_NullTheWrapper_When_SourcesNameDifferentTypes()
    {
        // arrange
        const string replyA =
            """
            {"data":{"wrapper":{"node":{"__typename":"Account","username":"xavier"}},"alive":"yes"}}
            """;

        const string replyB =
            """
            {"data":{"wrapper":{"node":{"__typename":"Chat","text":"x-ray"}}}}
            """;

        await using var gateway = await ComposeAsync(replyA, replyB);

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query WrapperDifferentMembers {
                      wrapper {
                        node(id: "x2") {
                          ... on Account {
                            username
                          }
                          ... on Chat {
                            text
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
                  "message": "Cannot merge shared results with different runtime types.",
                  "path": [
                    "wrapper",
                    "node"
                  ]
                }
              ],
              "data": {
                "wrapper": null,
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task ListDisagree_Should_NullOnlyTheItem_When_SourcesNameDifferentTypesAtOneIndex()
    {
        // arrange
        const string replyA =
            """
            {"data":{"nodes":[{"__typename":"Account","username":"amber"},{"__typename":"Account","username":"xavier"},{"__typename":"Chat"}],"alive":"yes"}}
            """;

        const string replyB =
            """
            {"data":{"nodes":[{"__typename":"Account"},{"__typename":"Chat","text":"x-ray"},{"__typename":"Chat","text":"hello"}]}}
            """;

        await using var gateway = await ComposeAsync(replyA, replyB);

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query ListDisagree {
                      nodes(ids: ["a1", "x2", "c1"]) {
                        ... on Account {
                          username
                        }
                        ... on Chat {
                          text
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
                    "nodes",
                    1
                  ]
                }
              ],
              "data": {
                "nodes": [
                  {
                    "username": "amber"
                  },
                  null,
                  {
                    "text": "hello"
                  }
                ],
                "alive": "yes"
              }
            }
            """);
    }

    private static Task<FusionGateway> ComposeAsync(string replyA, string replyB)
        => FusionGatewayBuilder.ComposeAsync(
            ("a", () => ScriptedSubgraph.BuildAsync("a", SourceASdl, _ => ScriptedReply.Json(replyA))),
            ("b", () => ScriptedSubgraph.BuildAsync("b", SourceBSdl, _ => ScriptedReply.Json(replyB))));
}
