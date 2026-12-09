using HotChocolate.Execution;
using HotChocolate.Fusion.Conformance.ContextNoFallback;

namespace HotChocolate.Fusion.Conformance.ContextUnmatchedCondition;

[Trait("Category", "Conformance")]
public sealed class ContextUnmatchedConditionTests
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
          book: Holder
          clip: Holder
        }

        interface Holder @context(name: "ctx") {
          id: ID!
          leaf: Leaf
        }

        type Book implements Holder {
          id: ID!
          bookTag: String
          leaf: Leaf
        }

        type Clip implements Holder {
          id: ID!
          leaf: Leaf
        }

        type Leaf @key(fields: "id") {
          id: ID!
          seen(tag: String @fromContext(field: "$ctx ... on Root { tag } ... on Book { bookTag }")): String
        }
        """;

    private const string RootReply =
        """
        {"data":{"root":{"leaf":{"id":"l0"},"book":{"__typename":"Book","id":"b1","leaf":{"id":"l1"},"bookTag":"book-tag"},"clip":{"__typename":"Clip","id":"c1","leaf":{"id":"l2"}},"tag":"root-tag"}}}
        """;

    [Fact]
    public async Task NestedCondition_Should_OmitTheArgument_When_TheNestedTypeDoesNotMatch()
    {
        // arrange
        var sdl = TreeSdl.Replace(
            "$ctx ... on Root { tag } ... on Book { bookTag }",
            "$ctx { book { ... on Book { bookTag } } }")
            .Replace("interface Holder @context(name: \"ctx\")", "interface Holder");
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("tree", () => ScriptedSubgraph.BuildAsync(
                "tree",
                sdl,
                request => request.Query?.Contains("_entities", StringComparison.Ordinal) == true
                    ? ScriptedReply.Json(TagEntityReplies.Answer(request))
                    : ScriptedReply.Json("""{"data":{"root":{"leaf":{"id":"l0"},"book":{"__typename":"Clip"}}}}"""))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query { root { leaf { id seen } } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "root": {
                  "leaf": {
                    "id": "l0",
                    "seen": "tag:absent"
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public async Task NestedCondition_Should_ReportMissingInput_When_TheArgumentIsNonNull()
    {
        // arrange
        var sdl = TreeSdl.Replace(
            "$ctx ... on Root { tag } ... on Book { bookTag }",
            "$ctx { book { ... on Book { bookTag } } }")
            .Replace("interface Holder @context(name: \"ctx\")", "interface Holder")
            .Replace("book: Holder", "book: Holder!")
            .Replace("bookTag: String", "bookTag: String!")
            .Replace("seen(tag: String @fromContext", "seen(tag: String! @fromContext");
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("tree", () => ScriptedSubgraph.BuildAsync(
                "tree",
                sdl,
                request => request.Query?.Contains("_entities", StringComparison.Ordinal) == true
                    ? ScriptedReply.Json(TagEntityReplies.Answer(request))
                    : ScriptedReply.Json("""{"data":{"root":{"leaf":{"id":"l0"},"book":{"__typename":"Clip"}}}}"""))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query { root { leaf { id seen } } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "A value that this field requires is not available.",
                  "path": [
                    "root",
                    "leaf",
                    "seen"
                  ]
                }
              ],
              "data": {
                "root": {
                  "leaf": {
                    "id": "l0",
                    "seen": null
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public async Task UnmatchedCondition_Should_OmitTheArgument_When_TheSetterHasNoConditionForTheType()
    {
        // arrange
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("tree", () => ScriptedSubgraph.BuildAsync(
                "tree",
                TreeSdl,
                request => request.Query?.Contains("_entities", StringComparison.Ordinal) == true
                    ? ScriptedReply.Json(TagEntityReplies.Answer(request))
                    : ScriptedReply.Json(RootReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query UnmatchedCondition {
                      root {
                        leaf {
                          id
                          seen
                        }
                        book {
                          id
                          leaf {
                            id
                            seen
                          }
                        }
                        clip {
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
              "data": {
                "root": {
                  "leaf": {
                    "id": "l0",
                    "seen": "tag:root-tag"
                  },
                  "book": {
                    "id": "b1",
                    "leaf": {
                      "id": "l1",
                      "seen": "tag:book-tag"
                    }
                  },
                  "clip": {
                    "id": "c1",
                    "leaf": {
                      "id": "l2",
                      "seen": "tag:absent"
                    }
                  }
                }
              }
            }
            """);
    }
}
