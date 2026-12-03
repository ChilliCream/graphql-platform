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
    public async Task NarrowedInclude_Should_KeepThePlainField_When_VariableIsExplicitNull()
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
              "data": {
                "nodes": [
                  {
                    "id": "a"
                  },
                  {
                    "id": "b"
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task NarrowedSkip_Should_MergeTheConditionedField_When_VariableIsExplicitNull()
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
              "data": {
                "nodes": [
                  {
                    "id": "a"
                  },
                  {
                    "id": "b"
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
