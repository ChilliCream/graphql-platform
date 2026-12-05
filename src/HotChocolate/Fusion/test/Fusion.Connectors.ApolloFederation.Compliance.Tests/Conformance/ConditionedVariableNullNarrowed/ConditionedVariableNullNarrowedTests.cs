using System.Collections.Concurrent;
using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.ConditionedVariableNullNarrowed;

[Trait("Category", "Conformance")]
public sealed class ConditionedVariableNullNarrowedTests
{
    private const string ShapesSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          nodes: [Node]
        }

        interface Node {
          id: ID
        }

        type A implements Node {
          id: ID
        }

        type B implements Node {
          id: ID
        }
        """;

    private const string NodesReply =
        """
        {"data":{"nodes":[{"__typename":"A","id":"a"},{"__typename":"B","id":"b"}]}}
        """;

    [Fact]
    public async Task NarrowedInclude_Should_NullOnlyTheMatchingItemWithAnError_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query NarrowedInclude($v: Boolean = true) {
              nodes {
                id
                ... on A {
                  id @include(if: $v)
                }
              }
            }
            """;

        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "nodes",
                    0
                  ]
                }
              ],
              "data": {
                "nodes": [
                  null,
                  {
                    "id": "b"
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task NarrowedSkip_Should_NullOnlyTheMatchingItemWithAnError_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query NarrowedSkip($v: Boolean = true) {
              nodes {
                id
                ... on A {
                  id @skip(if: $v)
                }
              }
            }
            """;

        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Argument \"@skip(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "nodes",
                    0
                  ]
                }
              ],
              "data": {
                "nodes": [
                  null,
                  {
                    "id": "b"
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task CoveringLookup_Should_NullOnlyTheMatchingItem_When_ConcreteTypeBecomesKnown()
    {
        // arrange
        const string identitySdl = """
            extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

            type Query { ready: Boolean }
            interface Media @key(fields: "id") { id: ID! }
            type Book implements Media @key(fields: "id") { id: ID! title: String }
            type Film implements Media @key(fields: "id") { id: ID! }
            """;
        const string standInSdl = """
            extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@interfaceObject"])

            type Query { media: [Media] }
            type Media @key(fields: "id") @interfaceObject { id: ID! views: Int }
            """;
        const string document = """
            query CoveringLookup($v: Boolean = true) {
              media {
                __typename
                views
                ... on Book { title @include(if: $v) }
              }
            }
            """;
        var identityRequests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("identity", () => ScriptedSubgraph.BuildAsync("identity", identitySdl, request =>
            {
                identityRequests.Enqueue(request);
                return ScriptedReply.Json("""
                    {"data":{"_entities":[{"__typename":"Book"},{"__typename":"Film"}]}}
                    """);
            })),
            ("standIn", () => ScriptedSubgraph.BuildAsync("standIn", standInSdl, _ => ScriptedReply.Json("""
                {"data":{"media":[{"__typename":"Media","id":"book","views":2},{"__typename":"Media","id":"film","views":3}]}}
                """))));

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        var request = Assert.Single(identityRequests);
        Assert.False(request.Variables!.Value.GetProperty("v").GetBoolean());
        result.MatchInlineSnapshot("""
            {
              "errors": [
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "media",
                    0
                  ]
                }
              ],
              "data": {
                "media": [
                  null,
                  {
                    "__typename": "Film",
                    "views": 3
                  }
                ]
              }
            }
            """);
    }

    private static Task<FusionGateway> ComposeAsync()
        => FusionGatewayBuilder.ComposeAsync(
            (
                "shapes",
                () => ScriptedSubgraph.BuildAsync(
                    "shapes",
                    ShapesSdl,
                    _ => ScriptedReply.Json(NodesReply))));

    private static async Task<IExecutionResult> ExecuteAsync(FusionGateway gateway, string document)
        => await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(document)
                .SetVariableValues(new Dictionary<string, object?> { ["v"] = null })
                .Build(),
            TestContext.Current.CancellationToken);
}
