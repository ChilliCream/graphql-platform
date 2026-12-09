using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.EntitiesInvalidElement;

[Trait("Category", "Conformance")]
public sealed class EntitiesInvalidElementTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          nestedForeignTag: [Product]
          nestedUnknownTag: [Product]
          memberNotObject: [Product]
        }

        type Product @key(fields: "id") {
          id: ID!
          name: String
        }
        """;

    private const string StockSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Product @key(fields: "id") {
          id: ID!
          price: Int
          origin: Origin
          supplier: Supplier
        }

        type Supplier {
          name: String
          country: String
        }

        union Origin = Farm | Factory

        type Farm {
          region: String
        }

        type Factory {
          city: String
        }
        """;

    [Fact]
    public async Task NestedForeignTag_Should_NullOnlyTheOrigin_When_TypenameIsNotAMemberOfTheUnion()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"nestedForeignTag":[{"id":"A","name":"Amber"},{"id":"NFOREIGN","name":"Nettle"},{"id":"C","name":"Coral"}]}}
            """;

        const string stockReply =
            """
            {"data":{"_entities":[{"price":10,"origin":{"__typename":"Farm","region":"North"}},{"price":20,"origin":{"__typename":"Supplier","region":"North"}},{"price":30,"origin":{"__typename":"Farm","region":"North"}}]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("stock", () => ScriptedSubgraph.BuildAsync(
                "stock",
                StockSdl,
                _ => ScriptedReply.Json(stockReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query NestedForeignTag {
                      nestedForeignTag {
                        id
                        name
                        price
                        origin {
                          __typename
                          ... on Farm { region }
                          ... on Factory { city }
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
                  "message": "Cannot resolve the runtime type of the abstract type 'Origin'.",
                  "path": [
                    "nestedForeignTag",
                    1,
                    "origin"
                  ]
                }
              ],
              "data": {
                "nestedForeignTag": [
                  {
                    "id": "A",
                    "name": "Amber",
                    "price": 10,
                    "origin": {
                      "__typename": "Farm",
                      "region": "North"
                    }
                  },
                  {
                    "id": "NFOREIGN",
                    "name": "Nettle",
                    "price": 20,
                    "origin": null
                  },
                  {
                    "id": "C",
                    "name": "Coral",
                    "price": 30,
                    "origin": {
                      "__typename": "Farm",
                      "region": "North"
                    }
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task NestedUnknownTag_Should_NullOnlyTheOrigin_When_TypenameNamesNoType()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"nestedUnknownTag":[{"id":"A","name":"Amber"},{"id":"NGHOST","name":"Nimbus"},{"id":"C","name":"Coral"}]}}
            """;

        const string stockReply =
            """
            {"data":{"_entities":[{"price":10,"origin":{"__typename":"Farm","region":"North"}},{"price":20,"origin":{"__typename":"Ghost","region":"North"}},{"price":30,"origin":{"__typename":"Farm","region":"North"}}]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("stock", () => ScriptedSubgraph.BuildAsync(
                "stock",
                StockSdl,
                _ => ScriptedReply.Json(stockReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query NestedUnknownTag {
                      nestedUnknownTag {
                        id
                        name
                        price
                        origin {
                          __typename
                          ... on Farm { region }
                          ... on Factory { city }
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
                  "message": "Cannot resolve the runtime type of the abstract type 'Origin'.",
                  "path": [
                    "nestedUnknownTag",
                    1,
                    "origin"
                  ]
                }
              ],
              "data": {
                "nestedUnknownTag": [
                  {
                    "id": "A",
                    "name": "Amber",
                    "price": 10,
                    "origin": {
                      "__typename": "Farm",
                      "region": "North"
                    }
                  },
                  {
                    "id": "NGHOST",
                    "name": "Nimbus",
                    "price": 20,
                    "origin": null
                  },
                  {
                    "id": "C",
                    "name": "Coral",
                    "price": 30,
                    "origin": {
                      "__typename": "Farm",
                      "region": "North"
                    }
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task MemberNotObject_Should_NullOnlyTheSupplier_When_TheSourceReturnsAStringForAnObject()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"memberNotObject":[{"id":"A","name":"Amber"},{"id":"MEMBER","name":"Moss"},{"id":"C","name":"Coral"}]}}
            """;

        const string stockReply =
            """
            {"data":{"_entities":[{"price":10,"supplier":{"name":"Acme","country":"NL"}},{"price":20,"supplier":"Acme"},{"price":30,"supplier":{"name":"Acme","country":"NL"}}]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("stock", () => ScriptedSubgraph.BuildAsync(
                "stock",
                StockSdl,
                _ => ScriptedReply.Json(stockReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query MemberNotObject {
                      memberNotObject {
                        id
                        name
                        price
                        supplier {
                          name
                          country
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
                  "message": "The source schema returned a value that is not valid for the type 'Supplier'.",
                  "path": [
                    "memberNotObject",
                    1,
                    "supplier"
                  ]
                }
              ],
              "data": {
                "memberNotObject": [
                  {
                    "id": "A",
                    "name": "Amber",
                    "price": 10,
                    "supplier": {
                      "name": "Acme",
                      "country": "NL"
                    }
                  },
                  {
                    "id": "MEMBER",
                    "name": "Moss",
                    "price": 20,
                    "supplier": null
                  },
                  {
                    "id": "C",
                    "name": "Coral",
                    "price": 30,
                    "supplier": {
                      "name": "Acme",
                      "country": "NL"
                    }
                  }
                ]
              }
            }
            """);
    }
}
