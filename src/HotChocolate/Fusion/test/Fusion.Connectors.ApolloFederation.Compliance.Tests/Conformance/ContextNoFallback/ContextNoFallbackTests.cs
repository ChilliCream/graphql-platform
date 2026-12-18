using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.ContextNoFallback;

[Trait("Category", "Conformance")]
public sealed class ContextNoFallbackTests
{
    private const string TreeSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.8", import: ["@key", "@context", "@fromContext"])

        type Query {
          root: Root
        }

        type Root @context(name: "ctx") {
          id: ID!
          info: Info
          leaf: Leaf
          healthy: Member
          hollow: Member
          blank: Member
          flawed: Member
          items: [Item]
          flawedItems: [Item]
          untypedItems: [Item]
        }

        type Info {
          tag: String
        }

        interface Item {
          id: ID!
          leaf: Leaf
        }

        type Member implements Item @context(name: "ctx") {
          id: ID!
          info: Info
          leaf: Leaf
        }

        type Other implements Item {
          id: ID!
          leaf: Leaf
        }

        type Leaf @key(fields: "id") {
          id: ID!
          seen(tag: String @fromContext(field: "$ctx { info { tag } }")): String
        }
        """;

    [Fact]
    public async Task MissingTypenameInterface_Should_NullOnlyTheItem_When_ItemHasNoTypename()
    {
        // arrange
        const string reply =
            """
            {"data":{"root":{"leaf":{"id":"l0"},"untypedItems":[{"id":"m5","leaf":{"id":"l5"},"info":{"tag":"member-tag-5"}},{"__typename":"Other","id":"o1","leaf":{"id":"l6"}}],"info":{"tag":"root-tag"}}}}
            """;

        const string seenReply =
            """
            {"data":{"_entities":[{"seen":"tag:root-tag"}]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("tree", () => ScriptedSubgraph.BuildAsync(
                "tree",
                TreeSdl,
                request => ScriptedReply.Json(
                    request.Query!.Contains("_entities", StringComparison.Ordinal)
                        ? seenReply
                        : reply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query MissingTypenameInterface {
                      root {
                        leaf {
                          id
                          seen
                        }
                        untypedItems {
                          id
                          leaf {
                            id
                            seen
                          }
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
                  "message": "Cannot resolve the runtime type of the abstract type 'Item'.",
                  "path": [
                    "root",
                    "untypedItems",
                    0
                  ]
                }
              ],
              "data": {
                "root": {
                  "leaf": {
                    "id": "l0",
                    "seen": "tag:root-tag"
                  },
                  "untypedItems": [
                    null,
                    {
                      "id": "o1",
                      "leaf": {
                        "id": "l6",
                        "seen": "tag:root-tag"
                      }
                    }
                  ]
                }
              }
            }
            """);
    }
}
