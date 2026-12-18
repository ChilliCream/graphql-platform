using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.ContextInterfaceSetter;

[Trait("Category", "Conformance")]
public sealed class ContextInterfaceSetterTests
{
    private const string TreeSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.8", import: ["@key", "@context", "@fromContext"])

        type Query {
          root: Root
        }

        type Root @context(name: "ctx") {
          id: ID!
          tag: String
          leaf: Leaf
          holders: [Holder]
          blank: Holder
          untyped: Holder
        }

        interface Holder @context(name: "ctx") {
          id: ID!
          leaf: Leaf
        }

        type Book implements Holder @context(name: "ctx") {
          id: ID!
          bookTag: String
          leaf: Leaf
        }

        type Film implements Holder {
          id: ID!
          filmTag: String
          leaf: Leaf
        }

        type Leaf @key(fields: "id") {
          id: ID!
          seen(tag: String @fromContext(field: "$ctx ... on Root { tag } ... on Book { bookTag } ... on Film { filmTag }")): String
        }
        """;

    [Fact]
    public async Task MissingTypename_Should_NullOnlyTheField_When_HolderHasNoTypename()
    {
        // arrange
        const string reply =
            """
            {"data":{"root":{"leaf":{"id":"l0"},"untyped":{"id":"b3","leaf":{"id":"l5"},"bookTag":"holder-tag-3"},"tag":"root-tag"}}}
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
                    query MissingTypename {
                      root {
                        leaf {
                          id
                          seen
                        }
                        untyped {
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
                  "message": "Cannot resolve the runtime type of the abstract type 'Holder'.",
                  "path": [
                    "root",
                    "untyped"
                  ]
                }
              ],
              "data": {
                "root": {
                  "leaf": {
                    "id": "l0",
                    "seen": "tag:root-tag"
                  },
                  "untyped": null
                }
              }
            }
            """);
    }
}
