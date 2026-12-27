using System.Collections.Concurrent;
using CookieCrumble.HotChocolate.Formatters;
using HotChocolate.ApolloFederation.Resolvers;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ApolloExternal = HotChocolate.ApolloFederation.Types.ExternalAttribute;
using ApolloKey = HotChocolate.ApolloFederation.Types.KeyAttribute;
using ApolloRequires = HotChocolate.ApolloFederation.Types.RequiresAttribute;
using ApolloShareable = HotChocolate.ApolloFederation.Types.ShareableAttribute;

namespace HotChocolate.Fusion;

public sealed class RequireLookupKeyTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_ResolveEachItemWithItsOwnRequirement_When_LookupBackUsesIdKey()
    {
        // arrange
        var orders = new ListOrders();
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "catalog",
                b => b.AddQueryType<CatalogById.Query>(),
                configureServices: s => s.AddSingleton(orders)));

        // act
        using var response = await ExecuteAsync(gateway, "{ products { slug name } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "products": [
                  {
                    "slug": "slug-1",
                    "name": "name-1:10"
                  },
                  {
                    "slug": "slug-2",
                    "name": "name-2:20"
                  },
                  {
                    "slug": "slug-3",
                    "name": "name-3:30"
                  }
                ]
              }
            }
            """);
        Assert.Equal(1, orders.GetCalls("products"));
    }

    [Fact]
    public async Task Execute_Should_ResolveEachItemWithItsOwnRequirement_When_LookupBackUsesSlugKey()
    {
        // arrange
        var orders = new ListOrders();
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "catalog",
                b => b.AddQueryType<CatalogBySlug.Query>(),
                configureServices: s => s.AddSingleton(orders)));

        // act
        using var response = await ExecuteAsync(gateway, "{ products { slug name } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "products": [
                  {
                    "slug": "slug-1",
                    "name": "name-1:10"
                  },
                  {
                    "slug": "slug-2",
                    "name": "name-2:20"
                  },
                  {
                    "slug": "slug-3",
                    "name": "name-3:30"
                  }
                ]
              }
            }
            """);
        Assert.Equal(1, orders.GetCalls("products"));
    }

    [Fact]
    public async Task Execute_Should_ResolveEachItemWithItsOwnRequirement_When_KeyIsSelectedAfterRequiringField()
    {
        // arrange
        var orders = new ListOrders();
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "catalog",
                b => b.AddQueryType<CatalogBySlug.Query>(),
                configureServices: s => s.AddSingleton(orders)));

        // act
        using var response = await ExecuteAsync(gateway, "{ products { code name slug } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "products": [
                  {
                    "code": "code-1",
                    "name": "name-1:10",
                    "slug": "slug-1"
                  },
                  {
                    "code": "code-2",
                    "name": "name-2:20",
                    "slug": "slug-2"
                  },
                  {
                    "code": "code-3",
                    "name": "name-3:30",
                    "slug": "slug-3"
                  }
                ]
              }
            }
            """);
        Assert.Equal(1, orders.GetCalls("products"));
    }

    [Fact]
    public async Task Execute_Should_ResolveRequirementOfTheSameObject_When_RootFieldReturnsAnotherObjectOnEveryCall()
    {
        // arrange
        var orders = new ListOrders();
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "catalog",
                b => b.AddQueryType<CatalogBySlug.Query>(),
                configureServices: s => s.AddSingleton(orders)));

        // act
        using var response = await ExecuteAsync(gateway, "{ featured { code name } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "featured": {
                  "code": "code-1",
                  "name": "name-1:10"
                }
              }
            }
            """);
        Assert.Equal(1, orders.GetCalls("featured"));
    }

    [Fact]
    public async Task Execute_Should_ResolveEachItemWithItsOwnRequirement_When_ListIsBelowAnotherList()
    {
        // arrange
        var orders = new ListOrders();
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "catalog",
                b => b.AddQueryType<CatalogBySlug.Query>(),
                configureServices: s => s.AddSingleton(orders)));

        // act
        using var response = await ExecuteAsync(gateway, "{ brands { id products { code name } } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "brands": [
                  {
                    "id": 1,
                    "products": [
                      {
                        "code": "code-11",
                        "name": "name-11:110"
                      },
                      {
                        "code": "code-12",
                        "name": "name-12:120"
                      },
                      {
                        "code": "code-13",
                        "name": "name-13:130"
                      }
                    ]
                  },
                  {
                    "id": 2,
                    "products": [
                      {
                        "code": "code-21",
                        "name": "name-21:210"
                      },
                      {
                        "code": "code-22",
                        "name": "name-22:220"
                      },
                      {
                        "code": "code-23",
                        "name": "name-23:230"
                      }
                    ]
                  },
                  {
                    "id": 3,
                    "products": [
                      {
                        "code": "code-31",
                        "name": "name-31:310"
                      },
                      {
                        "code": "code-32",
                        "name": "name-32:320"
                      },
                      {
                        "code": "code-33",
                        "name": "name-33:330"
                      }
                    ]
                  }
                ]
              }
            }
            """);
        Assert.Equal(1, orders.GetCalls("brands"));
        Assert.Equal(1, orders.GetCalls("brand-1"));
    }

    [Fact]
    public async Task Execute_Should_RunMutationFieldOnce_When_MutationSelectsFieldWithRequirement()
    {
        // arrange
        var orders = new ListOrders();
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "catalog",
                b => b
                    .AddQueryType<CatalogBySlug.Query>()
                    .AddMutationType<CatalogBySlug.Mutation>(),
                configureServices: s => s.AddSingleton(orders)));

        // act
        using var response = await ExecuteAsync(gateway, "mutation { createProducts { code name } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "createProducts": [
                  {
                    "code": "code-1",
                    "name": "name-1:10"
                  },
                  {
                    "code": "code-2",
                    "name": "name-2:20"
                  },
                  {
                    "code": "code-3",
                    "name": "name-3:30"
                  }
                ]
              }
            }
            """);
        Assert.Equal(1, orders.GetCalls("createProducts"));
    }

    [Fact]
    public async Task Execute_Should_ResolveEachItemWithItsOwnRequirement_When_SubgraphsUseApolloFederation()
    {
        // arrange
        var orders = new ListOrders();
        using var catalog = CreateSourceSchema(
            "catalog",
            b => b
                .AddApolloFederation()
                .AddQueryType<ApolloCatalog.Query>(d => d.Name("Query")),
            configureServices: s => s.AddSingleton(orders));
        using var reviews = CreateSourceSchema(
            "reviews",
            b => b
                .AddApolloFederation()
                .AddQueryType(d => d.Name("Query"))
                .AddType<ApolloReviews.Product>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("catalog", catalog), ("reviews", reviews)],
            includeOperationPlan: false);

        // act
        using var response = await ExecuteAsync(gateway, "{ products { slug name } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "products": [
                  {
                    "slug": "slug-1",
                    "name": "name-1:10"
                  },
                  {
                    "slug": "slug-2",
                    "name": "name-2:20"
                  },
                  {
                    "slug": "slug-3",
                    "name": "name-3:30"
                  }
                ]
              }
            }
            """);
        Assert.Equal(1, orders.GetCalls("products"));
    }

    [Fact]
    public async Task Execute_Should_ResolveEachItemWithItsOwnRequirement_When_SiblingFieldIsDeferred()
    {
        // arrange
        var orders = new ListOrders();
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "catalog",
                b => b.AddQueryType<CatalogBySlug.Query>(),
                configureServices: s => s.AddSingleton(orders)));

        // act
        using var response = await PostAsync(gateway, "{ products { slug name ... @defer { code } } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "kind": "stable-stream",
              "payloadCount": 2,
              "initial": {
                "data": {
                  "products": [
                    {
                      "name": "name-1:10",
                      "slug": "slug-1"
                    },
                    {
                      "name": "name-2:20",
                      "slug": "slug-2"
                    },
                    {
                      "name": "name-3:30",
                      "slug": "slug-3"
                    }
                  ]
                }
              },
              "pending": [
                {
                  "id": "0",
                  "path": [
                    "products"
                  ]
                }
              ],
              "incremental": [
                {
                  "id": "0",
                  "path": [
                    "products"
                  ],
                  "subPath": [
                    0
                  ],
                  "data": {
                    "code": "code-1"
                  }
                },
                {
                  "id": "0",
                  "path": [
                    "products"
                  ],
                  "subPath": [
                    1
                  ],
                  "data": {
                    "code": "code-2"
                  }
                },
                {
                  "id": "0",
                  "path": [
                    "products"
                  ],
                  "subPath": [
                    2
                  ],
                  "data": {
                    "code": "code-3"
                  }
                }
              ],
              "completed": [
                {
                  "id": "0"
                }
              ],
              "final": {
                "data": {
                  "products": [
                    {
                      "code": "code-1",
                      "name": "name-1:10",
                      "slug": "slug-1"
                    },
                    {
                      "code": "code-2",
                      "name": "name-2:20",
                      "slug": "slug-2"
                    },
                    {
                      "code": "code-3",
                      "name": "name-3:30",
                      "slug": "slug-3"
                    }
                  ]
                }
              }
            }

            """,
            SnapshotValueFormatters.GraphQLHttpStable);
        Assert.Equal(1, orders.GetCalls("products"));
    }

    [Fact]
    public async Task Execute_Should_ResolveEachItemWithItsOwnRequirements_When_DeferredFieldHasAnotherRequirement()
    {
        // arrange
        var orders = new ListOrders();
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "catalog",
                b => b
                    .AddQueryType<CatalogBySlug.Query>()
                    .AddTypeExtension<CatalogBySlug.ProductTitle>(),
                configureServices: s => s.AddSingleton(orders)),
            CreateSourceSchema(
                "stocks",
                b => b.AddQueryType<Stocks.Query>()));

        // act
        using var response = await PostAsync(gateway, "{ products { code name ... @defer { title } } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "kind": "stable-stream",
              "payloadCount": 2,
              "initial": {
                "data": {
                  "products": [
                    {
                      "code": "code-1",
                      "name": "name-1:10"
                    },
                    {
                      "code": "code-2",
                      "name": "name-2:20"
                    },
                    {
                      "code": "code-3",
                      "name": "name-3:30"
                    }
                  ]
                }
              },
              "pending": [
                {
                  "id": "0",
                  "path": [
                    "products"
                  ]
                }
              ],
              "incremental": [
                {
                  "id": "0",
                  "path": [
                    "products"
                  ],
                  "subPath": [
                    0
                  ],
                  "data": {
                    "title": "title-1:100"
                  }
                },
                {
                  "id": "0",
                  "path": [
                    "products"
                  ],
                  "subPath": [
                    1
                  ],
                  "data": {
                    "title": "title-2:200"
                  }
                },
                {
                  "id": "0",
                  "path": [
                    "products"
                  ],
                  "subPath": [
                    2
                  ],
                  "data": {
                    "title": "title-3:300"
                  }
                }
              ],
              "completed": [
                {
                  "id": "0"
                }
              ],
              "final": {
                "data": {
                  "products": [
                    {
                      "code": "code-1",
                      "name": "name-1:10",
                      "title": "title-1:100"
                    },
                    {
                      "code": "code-2",
                      "name": "name-2:20",
                      "title": "title-2:200"
                    },
                    {
                      "code": "code-3",
                      "name": "name-3:30",
                      "title": "title-3:300"
                    }
                  ]
                }
              }
            }

            """,
            SnapshotValueFormatters.GraphQLHttpStable);
        Assert.Equal(1, orders.GetCalls("products"));
    }

    private async Task<Gateway> CreateGatewayAsync(TestServer catalog, TestServer? stocks = null)
    {
        var reviews = CreateSourceSchema(
            "reviews",
            b => b.AddQueryType<Reviews.Query>());

        return await CreateCompositeSchemaAsync(
            stocks is null
                ? [("catalog", catalog), ("reviews", reviews)]
                : [("catalog", catalog), ("reviews", reviews), ("stocks", stocks)],
            includeOperationPlan: false);
    }

    private static async Task<OperationResult> ExecuteAsync(Gateway gateway, string operation)
    {
        using var result = await PostAsync(gateway, operation);
        return await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
    }

    private static Task<GraphQLHttpResponse> PostAsync(Gateway gateway, string operation)
    {
        var client = GraphQLHttpClient.Create(gateway.CreateClient());
        return client.PostAsync(
            new OperationRequest(operation),
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Counts the calls of each list and returns its items in another order on every call.
    /// </summary>
    public sealed class ListOrders
    {
        private static readonly int[][] s_orders =
        [
            [1, 2, 3],
            [2, 3, 1],
            [3, 1, 2],
            [1, 3, 2],
            [3, 2, 1],
            [2, 1, 3]
        ];

        private readonly ConcurrentDictionary<string, int> _calls = new();

        public int Call(string list) => _calls.AddOrUpdate(list, 1, (_, calls) => calls + 1);

        public int[] Next(string list) => s_orders[(Call(list) - 1) % s_orders.Length];

        public int GetCalls(string list) => _calls.GetValueOrDefault(list);
    }

    [GraphQLName("Product")]
    public sealed class CatalogProduct(int id)
    {
        public int Id => id;

        public string Slug => $"slug-{id}";

        public string Code => $"code-{id}";

        [Shareable]
        public string Sku => $"sku-{id}";

        public string GetName([Require("rating")] double rating) => $"name-{id}:{rating}";
    }

    public static class CatalogById
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public CatalogProduct? GetProductById(int id) => new(id);

            public CatalogProduct[] GetProducts([Service] ListOrders orders)
                => [.. orders.Next("products").Select(id => new CatalogProduct(id))];
        }
    }

    public static class CatalogBySlug
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public CatalogProduct? GetProductBySlug(string slug) => new(int.Parse(slug[5..]));

            public CatalogProduct[] GetProducts([Service] ListOrders orders)
                => [.. orders.Next("products").Select(id => new CatalogProduct(id))];

            public CatalogProduct GetFeatured([Service] ListOrders orders)
                => new(orders.Call("featured"));

            public Brand[] GetBrands([Service] ListOrders orders)
                => [.. orders.Next("brands").Select(id => new Brand(id))];
        }

        public sealed class Mutation
        {
            public CatalogProduct[] CreateProducts([Service] ListOrders orders)
                => [.. orders.Next("createProducts").Select(id => new CatalogProduct(id))];
        }

        [ExtendObjectType("Product")]
        public sealed class ProductTitle
        {
            public string GetTitle([Parent] CatalogProduct product, [Require("stock")] int stock)
                => $"title-{product.Id}:{stock}";
        }

        public sealed class Brand(int id)
        {
            public int Id => id;

            public CatalogProduct[] GetProducts([Service] ListOrders orders)
                => [.. orders.Next($"brand-{id}").Select(item => new CatalogProduct((id * 10) + item))];
        }
    }

    public static class Reviews
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Product? GetProductBySku(string sku) => new(sku);
        }

        public sealed class Product(string sku)
        {
            [Shareable]
            public string Sku => sku;

            public double Rating => int.Parse(sku[4..]) * 10;
        }
    }

    public static class Stocks
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Product? GetProductBySku(string sku) => new(sku);
        }

        public sealed class Product(string sku)
        {
            [Shareable]
            public string Sku => sku;

            public int Stock => int.Parse(sku[4..]) * 100;
        }
    }

    public static class ApolloCatalog
    {
        public sealed class Query
        {
            public Product[] GetProducts([Service] ListOrders orders)
                => [.. orders.Next("products").Select(id => new Product { Id = id })];
        }

        [ApolloKey("id")]
        public sealed class Product
        {
            public int Id { get; init; }

            public string Slug => $"slug-{Id}";

            [ApolloShareable]
            public string Sku => $"sku-{Id}";

            [ApolloExternal]
            public double? Rating { get; init; }

            [ApolloRequires("rating")]
            public string GetName() => $"name-{Id}:{Rating}";

            [ReferenceResolver]
            public static Product ResolveReference(int id) => new() { Id = id };
        }
    }

    public static class ApolloReviews
    {
        [ApolloKey("sku")]
        public sealed class Product
        {
            [ApolloShareable]
            public required string Sku { get; init; }

            public double GetRating() => int.Parse(Sku[4..]) * 10;

            [ReferenceResolver]
            public static Product ResolveReference(string sku) => new() { Sku = sku };
        }
    }
}
