using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.InaccessibleObject;

[Trait("Category", "Conformance")]
public sealed class InaccessibleObjectTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@inaccessible"])

        interface Item {
          id: ID!
          common: String
        }

        type Visible implements Item @key(fields: "id") {
          id: ID!
          common: String
          shown: String
        }

        type Private implements Item @inaccessible {
          id: ID!
          common: String
          secret: String
        }

        type Query {
          hidden: Item
          shown: Item
          list: [Item]
          listRequired: [Item]!
          listOfRequired: [Item!]
          nested: [[Item!]!]
          boxed: Boxed
          alive: String
        }

        type Boxed {
          hidden: Item!
          listOfRequired: [Item!]!
        }
        """;

    [Fact]
    public async Task Nullable_Should_ReportTheHiddenObject_When_ObjectIsNullable()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"hidden":{"__typename":"Private","id":"p1","common":"common-p1"},"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query Nullable {
                      hidden {
                        id
                        common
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
                  "message": "The source schema returned an object whose type is not part of the schema.",
                  "path": [
                    "hidden"
                  ]
                }
              ],
              "data": {
                "hidden": null,
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task List_Should_ReportTheHiddenItem_When_ItemIsNullable()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"list":[{"__typename":"Visible","id":"v1","common":"common-v1"},{"__typename":"Private","id":"p1","common":"common-p1"},{"__typename":"Visible","id":"v2","common":"common-v2"}],"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query List {
                      list {
                        id
                        common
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
                  "message": "The source schema returned an object whose type is not part of the schema.",
                  "path": [
                    "list",
                    1
                  ]
                }
              ],
              "data": {
                "list": [
                  {
                    "id": "v1",
                    "common": "common-v1"
                  },
                  null,
                  {
                    "id": "v2",
                    "common": "common-v2"
                  }
                ],
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task ListRequired_Should_ReportTheHiddenItem_When_ListIsNonNull()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"listRequired":[{"__typename":"Visible","id":"v1","common":"common-v1"},{"__typename":"Private","id":"p1","common":"common-p1"},{"__typename":"Visible","id":"v2","common":"common-v2"}],"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query ListRequired {
                      listRequired {
                        id
                        common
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
                  "message": "The source schema returned an object whose type is not part of the schema.",
                  "path": [
                    "listRequired",
                    1
                  ]
                }
              ],
              "data": {
                "listRequired": [
                  {
                    "id": "v1",
                    "common": "common-v1"
                  },
                  null,
                  {
                    "id": "v2",
                    "common": "common-v2"
                  }
                ],
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task ListOfRequired_Should_ReportTheHiddenItem_When_ItemIsNonNull()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"listOfRequired":[{"__typename":"Visible","id":"v1","common":"common-v1"},{"__typename":"Private","id":"p1","common":"common-p1"},{"__typename":"Visible","id":"v2","common":"common-v2"}],"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query ListOfRequired {
                      listOfRequired {
                        id
                        common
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
                  "message": "The source schema returned an object whose type is not part of the schema.",
                  "path": [
                    "listOfRequired",
                    1
                  ]
                }
              ],
              "data": {
                "listOfRequired": null,
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task Nested_Should_ReportTheHiddenItem_When_ItemsAreNonNull()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"nested":[[{"__typename":"Visible","id":"v1","common":"common-v1"}],[{"__typename":"Visible","id":"v2","common":"common-v2"},{"__typename":"Private","id":"p1","common":"common-p1"}]],"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query Nested {
                      nested {
                        id
                        common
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
                  "message": "The source schema returned an object whose type is not part of the schema.",
                  "path": [
                    "nested",
                    1,
                    1
                  ]
                }
              ],
              "data": {
                "nested": null,
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task BoxedNonNull_Should_ReportTheHiddenObject_When_FieldIsNonNull()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"boxed":{"hidden":{"__typename":"Private","id":"p1","common":"common-p1"}},"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query BoxedNonNull {
                      boxed {
                        hidden {
                          id
                          common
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
                  "message": "The source schema returned an object whose type is not part of the schema.",
                  "path": [
                    "boxed",
                    "hidden"
                  ]
                }
              ],
              "data": {
                "boxed": null,
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task BoxedListOfRequired_Should_ReportTheHiddenItem_When_ListIsNonNull()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"boxed":{"listOfRequired":[{"__typename":"Visible","id":"v1","common":"common-v1"},{"__typename":"Private","id":"p1","common":"common-p1"},{"__typename":"Visible","id":"v2","common":"common-v2"}]},"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query BoxedListOfRequired {
                      boxed {
                        listOfRequired {
                          id
                          common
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
                  "message": "The source schema returned an object whose type is not part of the schema.",
                  "path": [
                    "boxed",
                    "listOfRequired",
                    1
                  ]
                }
              ],
              "data": {
                "boxed": null,
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task Typename_Should_ReportTheHiddenItem_When_TypenameIsSelected()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"list":[{"__typename":"Visible","id":"v1","common":"common-v1"},{"__typename":"Private","id":"p1","common":"common-p1"},{"__typename":"Visible","id":"v2","common":"common-v2"}],"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query Typename {
                      list {
                        __typename
                        id
                        common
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
                  "message": "The source schema returned an object whose type is not part of the schema.",
                  "path": [
                    "list",
                    1
                  ]
                }
              ],
              "data": {
                "list": [
                  {
                    "__typename": "Visible",
                    "id": "v1",
                    "common": "common-v1"
                  },
                  null,
                  {
                    "__typename": "Visible",
                    "id": "v2",
                    "common": "common-v2"
                  }
                ],
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task SingleTypename_Should_ReportTheHiddenObject_When_TypenameIsSelected()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"hidden":{"__typename":"Private","id":"p1","common":"common-p1"},"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query SingleTypename {
                      hidden {
                        __typename
                        id
                        common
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
                  "message": "The source schema returned an object whose type is not part of the schema.",
                  "path": [
                    "hidden"
                  ]
                }
              ],
              "data": {
                "hidden": null,
                "alive": "yes"
              }
            }
            """);
    }
}
