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

    private const string NullIntermediateReply =
        """
        {"data":{"root":{"leaf":{"id":"l0"},"hollow":{"id":"m2","leaf":{"id":"l2"},"info":null},"info":{"tag":"root-tag"}}}}
        """;

    private const string WrittenInterfaceReply =
        """
        {"data":{"root":{"leaf":{"id":"l0"},"items":[{"__typename":"Member","id":"m1","leaf":{"id":"l1"},"info":{"tag":"member-tag"}},{"__typename":"Member","id":"m2","leaf":{"id":"l2"},"info":null},{"__typename":"Member","id":"m3","leaf":{"id":"l3"},"info":{"tag":null}},{"__typename":"Other","id":"o1","leaf":{"id":"l6"}}],"info":{"tag":"root-tag"}}}}
        """;

    [Fact]
    public async Task NullIntermediate_Should_OmitTheArgument_When_ContextSelectionReachesNoValue()
    {
        // arrange
        await using var gateway = await ComposeAsync(NullIntermediateReply);

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query NullIntermediate {
                      root {
                        leaf {
                          id
                          seen
                        }
                        hollow {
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
                  "hollow": {
                    "id": "m2",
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

    [Fact]
    public async Task WrittenInterface_Should_OmitTheArgumentOnlyForTheRowWithoutValue_When_MembersSetTheirOwnContext()
    {
        // arrange
        await using var gateway = await ComposeAsync(WrittenInterfaceReply);

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query WrittenInterface {
                      root {
                        leaf {
                          id
                          seen
                        }
                        items {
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
                  "items": [
                    {
                      "id": "m1",
                      "leaf": {
                        "id": "l1",
                        "seen": "tag:member-tag"
                      }
                    },
                    {
                      "id": "m2",
                      "leaf": {
                        "id": "l2",
                        "seen": "tag:absent"
                      }
                    },
                    {
                      "id": "m3",
                      "leaf": {
                        "id": "l3",
                        "seen": "tag:null"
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
                    ? ScriptedReply.Json(TagEntityReplies.Answer(request))
                    : ScriptedReply.Json(rootReply))));
}
