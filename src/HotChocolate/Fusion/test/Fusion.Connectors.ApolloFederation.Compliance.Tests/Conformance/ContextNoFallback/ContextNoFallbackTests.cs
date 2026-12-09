using System.Text;
using System.Text.Json;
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

    private const string MissingFieldReply =
        """
        {"data":{"root":{"leaf":{"id":"l0"},"flawed":{"id":"m4","leaf":{"id":"l4"},"info":{}},"info":{"tag":"root-tag"}}}}
        """;

    private const string MissingFieldInterfaceReply =
        """
        {"data":{"root":{"leaf":{"id":"l0"},"flawedItems":[{"__typename":"Member","id":"m1","leaf":{"id":"l1"},"info":{"tag":"member-tag"}},{"__typename":"Member","id":"m4","leaf":{"id":"l4"},"info":{}},{"__typename":"Other","id":"o1","leaf":{"id":"l6"}}],"info":{"tag":"root-tag"}}}}
        """;

    [Fact]
    public async Task MissingField_Should_ReportErrorAtConsumer_When_ContextReplyLacksTheValue()
    {
        // arrange
        await using var gateway = await ComposeAsync(MissingFieldReply);

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query MissingField {
                      root {
                        leaf {
                          id
                          seen
                        }
                        flawed {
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
                  "message": "A value that this field requires is not available.",
                  "path": [
                    "root",
                    "flawed",
                    "leaf",
                    "seen"
                  ]
                }
              ],
              "data": {
                "root": {
                  "leaf": {
                    "id": "l0",
                    "seen": "tag:root-tag"
                  },
                  "flawed": {
                    "id": "m4",
                    "leaf": {
                      "id": "l4",
                      "seen": null
                    }
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public async Task MissingFieldInterface_Should_ReportErrorAtConsumerRowOnly_When_ContextReplyLacksTheValueForOneRow()
    {
        // arrange
        await using var gateway = await ComposeAsync(MissingFieldInterfaceReply);

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query MissingFieldInterface {
                      root {
                        leaf {
                          id
                          seen
                        }
                        flawedItems {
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
                  "message": "A value that this field requires is not available.",
                  "path": [
                    "root",
                    "flawedItems",
                    1,
                    "leaf",
                    "seen"
                  ]
                }
              ],
              "data": {
                "root": {
                  "leaf": {
                    "id": "l0",
                    "seen": "tag:root-tag"
                  },
                  "flawedItems": [
                    {
                      "id": "m1",
                      "leaf": {
                        "id": "l1",
                        "seen": "tag:member-tag"
                      }
                    },
                    {
                      "id": "m4",
                      "leaf": {
                        "id": "l4",
                        "seen": null
                      }
                    },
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

    private static Task<FusionGateway> ComposeAsync(string rootReply)
        => FusionGatewayBuilder.ComposeAsync(
            ("tree", () => ScriptedSubgraph.BuildAsync(
                "tree",
                TreeSdl,
                request => request.Query?.Contains("_entities", StringComparison.Ordinal) == true
                    ? ScriptedReply.Json(AnswerEntities(request))
                    : ScriptedReply.Json(rootReply))));

    // Answers every representations variable with the tag that the request sent for it.
    private static string AnswerEntities(ScriptedRequest request)
    {
        const string representations = "representations";
        using var stream = new MemoryStream();

        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("data");

            foreach (var variable in request.Variables!.Value.EnumerateObject())
            {
                if (!variable.Name.EndsWith(representations, StringComparison.Ordinal))
                {
                    continue;
                }

                var prefix = variable.Name[..^representations.Length];
                var tag = request.Variables.Value.EnumerateObject()
                    .Single(p => p.Name.StartsWith(prefix, StringComparison.Ordinal)
                        && p.Name.EndsWith("_tag", StringComparison.Ordinal))
                    .Value.GetString();

                writer.WriteStartArray(prefix + "_entities");

                foreach (var _ in variable.Value.EnumerateArray())
                {
                    writer.WriteStartObject();
                    writer.WriteString("seen", "tag:" + tag);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
