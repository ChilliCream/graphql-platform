using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.SharedUnion;

[Trait("Category", "Conformance")]
public sealed class SharedUnionTests
{
    private const string SourceASdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@shareable"])

        type Query {
          rootA(id: ID!): Container
          shared: Container @shareable
        }

        type Container @key(fields: "id") {
          id: ID!
          wrapper: Wrapper @shareable
        }

        type Wrapper @shareable {
          actions: [Action!]!
        }

        union Action = Common | OnlyA

        type Common @shareable {
          label: String
          inner: Wrapper
        }

        type OnlyA {
          a: String
          strict: String!
        }
        """;

    private const string SourceBSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@shareable"])

        type Query {
          rootB(id: ID!): Container
          shared: Container @shareable
        }

        type Container @key(fields: "id") {
          id: ID!
          wrapper: Wrapper @shareable
        }

        type Wrapper @shareable {
          actions: [Action!]!
        }

        union Action = Common | OnlyB

        type Common @shareable {
          label: String
          inner: Wrapper
        }

        type OnlyB {
          b: String
        }
        """;

    private const string SourceAReply =
        """
        {"errors":[{"message":"strict unavailable for the row \"nonnull-failure: a\"","locations":[{"line":1,"column":144}],"path":["rootA","wrapper","actions",1,"strict"],"extensions":{"code":"STRICT_UNAVAILABLE"}}],"data":{"rootA":{"wrapper":null}}}
        """;

    [Fact]
    public async Task MemberNonNullFailure_Should_ReportErrorAtFailedMemberField_When_ItNulledTheWrapper()
    {
        // arrange
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("a", () => ScriptedSubgraph.BuildAsync(
                "a",
                SourceASdl,
                _ => ScriptedReply.Json(SourceAReply))),
            ("b", () => ScriptedSubgraph.BuildAsync(
                "b",
                SourceBSdl,
                _ => ScriptedReply.Json("""{"data":{}}"""))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query MemberNonNullFailure {
                      rootA(id: "nonnull-failure") {
                        wrapper {
                          actions {
                            __typename
                            ... on Common { label }
                            ... on OnlyA { a strict }
                            ... on OnlyB { b }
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
                  "message": "strict unavailable for the row \"nonnull-failure: a\"",
                  "path": [
                    "rootA",
                    "wrapper",
                    "actions",
                    1,
                    "strict"
                  ],
                  "extensions": {
                    "code": "STRICT_UNAVAILABLE"
                  }
                }
              ],
              "data": {
                "rootA": {
                  "wrapper": null
                }
              }
            }
            """);
    }
}
