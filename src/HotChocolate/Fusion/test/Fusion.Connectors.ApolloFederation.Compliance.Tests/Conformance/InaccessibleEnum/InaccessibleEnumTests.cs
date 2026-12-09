using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.InaccessibleEnum;

[Trait("Category", "Conformance")]
public sealed class InaccessibleEnumTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          products: [Product]
        }

        type Product @key(fields: "sku") {
          sku: ID!
          name: String
        }
        """;

    private const string TaxonomySdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@inaccessible"])

        enum Kind {
          VISIBLE
          HIDDEN @inaccessible
        }

        type Product @key(fields: "sku") {
          sku: ID!
          kind: Kind
          kindRequired: Kind!
          kinds: [Kind!]
          kindsRequired: [Kind!]!
          kindsNullableItems: [Kind]!
        }
        """;

    private const string CatalogReply =
        """
        {"data":{"products":[{"name":"Amber","sku":"A"},{"name":"Blue","sku":"B"},{"name":"Coral","sku":"C"}]}}
        """;

    [Fact]
    public async Task Nullable_Should_NullTheField_When_EnumValueIsInaccessible()
    {
        // arrange
        const string taxonomyReply =
            """
            {"data":{"_entities":[{"kind":"VISIBLE"},{"kind":"HIDDEN"},{"kind":"VISIBLE"}]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(CatalogReply))),
            ("taxonomy", () => ScriptedSubgraph.BuildAsync(
                "taxonomy",
                TaxonomySdl,
                _ => ScriptedReply.Json(taxonomyReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query Nullable {
                      products {
                        name
                        kind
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
                  "message": "The source schema returned a value that is not valid for the type 'Kind'.",
                  "path": [
                    "products",
                    1,
                    "kind"
                  ]
                }
              ],
              "data": {
                "products": [
                  {
                    "name": "Amber",
                    "kind": "VISIBLE"
                  },
                  {
                    "name": "Blue",
                    "kind": null
                  },
                  {
                    "name": "Coral",
                    "kind": "VISIBLE"
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task NonNull_Should_NullTheProduct_When_EnumValueIsInaccessible()
    {
        // arrange
        const string taxonomyReply =
            """
            {"data":{"_entities":[{"kindRequired":"VISIBLE"},{"kindRequired":"HIDDEN"},{"kindRequired":"VISIBLE"}]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(CatalogReply))),
            ("taxonomy", () => ScriptedSubgraph.BuildAsync(
                "taxonomy",
                TaxonomySdl,
                _ => ScriptedReply.Json(taxonomyReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query NonNull {
                      products {
                        name
                        kindRequired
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
                  "message": "The source schema returned a value that is not valid for the type 'Kind!'.",
                  "path": [
                    "products",
                    1,
                    "kindRequired"
                  ]
                }
              ],
              "data": {
                "products": [
                  {
                    "name": "Amber",
                    "kindRequired": "VISIBLE"
                  },
                  null,
                  {
                    "name": "Coral",
                    "kindRequired": "VISIBLE"
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task List_Should_NullTheList_When_ElementIsInaccessible()
    {
        // arrange
        const string taxonomyReply =
            """
            {"data":{"_entities":[{"kinds":["VISIBLE"]},{"kinds":["VISIBLE","HIDDEN"]},{"kinds":["VISIBLE","VISIBLE"]}]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(CatalogReply))),
            ("taxonomy", () => ScriptedSubgraph.BuildAsync(
                "taxonomy",
                TaxonomySdl,
                _ => ScriptedReply.Json(taxonomyReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query List {
                      products {
                        name
                        kinds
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
                  "message": "The source schema returned a value that is not valid for the type 'Kind!'.",
                  "path": [
                    "products",
                    1,
                    "kinds",
                    1
                  ]
                }
              ],
              "data": {
                "products": [
                  {
                    "name": "Amber",
                    "kinds": [
                      "VISIBLE"
                    ]
                  },
                  {
                    "name": "Blue",
                    "kinds": null
                  },
                  {
                    "name": "Coral",
                    "kinds": [
                      "VISIBLE",
                      "VISIBLE"
                    ]
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task ListRequiredItems_Should_NullTheProduct_When_ElementIsInaccessible()
    {
        // arrange
        const string taxonomyReply =
            """
            {"data":{"_entities":[{"kindsRequired":["VISIBLE"]},{"kindsRequired":["VISIBLE","HIDDEN"]},{"kindsRequired":["VISIBLE","VISIBLE"]}]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(CatalogReply))),
            ("taxonomy", () => ScriptedSubgraph.BuildAsync(
                "taxonomy",
                TaxonomySdl,
                _ => ScriptedReply.Json(taxonomyReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query ListRequiredItems {
                      products {
                        name
                        kindsRequired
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
                  "message": "The source schema returned a value that is not valid for the type 'Kind!'.",
                  "path": [
                    "products",
                    1,
                    "kindsRequired",
                    1
                  ]
                }
              ],
              "data": {
                "products": [
                  {
                    "name": "Amber",
                    "kindsRequired": [
                      "VISIBLE"
                    ]
                  },
                  null,
                  {
                    "name": "Coral",
                    "kindsRequired": [
                      "VISIBLE",
                      "VISIBLE"
                    ]
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task ListNullableItems_Should_NullTheElement_When_ElementIsInaccessible()
    {
        // arrange
        const string taxonomyReply =
            """
            {"data":{"_entities":[{"kindsNullableItems":["VISIBLE"]},{"kindsNullableItems":["VISIBLE","HIDDEN"]},{"kindsNullableItems":["VISIBLE","VISIBLE"]}]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(CatalogReply))),
            ("taxonomy", () => ScriptedSubgraph.BuildAsync(
                "taxonomy",
                TaxonomySdl,
                _ => ScriptedReply.Json(taxonomyReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query ListNullableItems {
                      products {
                        name
                        kindsNullableItems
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
                  "message": "The source schema returned a value that is not valid for the type 'Kind'.",
                  "path": [
                    "products",
                    1,
                    "kindsNullableItems",
                    1
                  ]
                }
              ],
              "data": {
                "products": [
                  {
                    "name": "Amber",
                    "kindsNullableItems": [
                      "VISIBLE"
                    ]
                  },
                  {
                    "name": "Blue",
                    "kindsNullableItems": [
                      "VISIBLE",
                      null
                    ]
                  },
                  {
                    "name": "Coral",
                    "kindsNullableItems": [
                      "VISIBLE",
                      "VISIBLE"
                    ]
                  }
                ]
              }
            }
            """);
    }
}
