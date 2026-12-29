using CookieCrumble.HotChocolate.Formatters;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireInDeferredFragmentTests : FusionTestBase
{
    [Fact]
    public async Task Require_Should_ReturnDeferredField_When_OtherDeferredFieldIsExcluded()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              firstOrder {
                id
                ... @defer {
                  price @include(if: $a)
                  cprice @include(if: $b)
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = true, ["b"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "kind": "stable-stream",
              "payloadCount": 2,
              "initial": {
                "data": {
                  "firstOrder": {
                    "id": "o1"
                  }
                }
              },
              "pending": [
                {
                  "id": "0",
                  "path": [
                    "firstOrder"
                  ]
                }
              ],
              "incremental": [
                {
                  "id": "0",
                  "path": [
                    "firstOrder"
                  ],
                  "data": {
                    "price": 110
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
                  "firstOrder": {
                    "id": "o1",
                    "price": 110
                  }
                }
              }
            }

            """,
            SnapshotValueFormatters.GraphQLHttpStable);
    }

    [Fact]
    public async Task Require_Should_ReturnDeferredFieldOfEveryOrder_When_FieldsBeforeFragmentAreSkipped()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($b: Boolean!) {
              orders {
                id
                seal @skip(if: $b)
                customer {
                  address {
                    id
                  }
                }
                ... @defer {
                  plain @skip(if: $b)
                  tariff @include(if: $b)
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["b"] = true });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "kind": "stable-stream",
              "payloadCount": 2,
              "initial": {
                "data": {
                  "orders": [
                    {
                      "customer": {
                        "address": {
                          "id": "d1"
                        }
                      },
                      "id": "o1"
                    },
                    {
                      "customer": {
                        "address": {
                          "id": "d2"
                        }
                      },
                      "id": "o2"
                    },
                    {
                      "customer": {
                        "address": {
                          "id": "d3"
                        }
                      },
                      "id": "o3"
                    }
                  ]
                }
              },
              "pending": [
                {
                  "id": "0",
                  "path": [
                    "orders"
                  ]
                }
              ],
              "incremental": [
                {
                  "id": "0",
                  "path": [
                    "orders"
                  ],
                  "subPath": [
                    0
                  ],
                  "data": {
                    "tariff": 131
                  }
                },
                {
                  "id": "0",
                  "path": [
                    "orders"
                  ],
                  "subPath": [
                    1
                  ],
                  "data": {
                    "tariff": 232
                  }
                },
                {
                  "id": "0",
                  "path": [
                    "orders"
                  ],
                  "subPath": [
                    2
                  ],
                  "data": {
                    "tariff": 333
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
                  "orders": [
                    {
                      "customer": {
                        "address": {
                          "id": "d1"
                        }
                      },
                      "id": "o1",
                      "tariff": 131
                    },
                    {
                      "customer": {
                        "address": {
                          "id": "d2"
                        }
                      },
                      "id": "o2",
                      "tariff": 232
                    },
                    {
                      "customer": {
                        "address": {
                          "id": "d3"
                        }
                      },
                      "id": "o3",
                      "tariff": 333
                    }
                  ]
                }
              }
            }

            """,
            SnapshotValueFormatters.GraphQLHttpStable);
    }

    private Task<Gateway> CreateGatewayAsync()
        => CreateCompositeSchemaAsync(
            [
                ("a", CreateSourceSchema("a", b => b.AddQueryType<Pricing.Query>())),
                ("b", CreateSourceSchema(
                    "b",
                    b => b
                        .AddQueryType<Shop.Query>()
                        .AddType<Shop.Customer>()
                        .AddType<Shop.Company>(),
                    configureServices: services => services.AddSingleton<Shop.OrderList>())),
                ("c", CreateSourceSchema("c", b => b.AddQueryType<Tariffs.Query>())),
                ("e", CreateSourceSchema("e", b => b.AddQueryType<Seals.Query>()))
            ],
            enableGlobalObjectIdentification: false);

    // The discount of customer cN is N * 10. The prices of order oN start with N, and its zone is N + 30.
    public static class Pricing
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);

            [Lookup]
            [Internal]
            public Customer? GetCustomerById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public string? Plain => $"plain {Id}";

            public int? Zone => GetNumber(Id) + 30;

            public int? GetPrice([Require("customer.discount")] int? discount)
                => (GetNumber(Id) * 100) + discount;

            public int? GetCprice([Require("customer.factor")] int? factor)
                => (GetNumber(Id) * 100) + factor;
        }

        [EntityKey("id")]
        public sealed record Customer(string Id)
        {
            public int? Discount => GetNumber(Id) * 10;

            [Shareable]
            public string? GetBadge([Require("boss<Customer>.id")] string? bossId) => $"badge{GetNumber(Id)}";
        }
    }

    // Order oN belongs to customer cN. The first six calls each return the orders in another order.
    public static class Shop
    {
        public sealed class Query
        {
            public List<Order> GetOrders([Service] OrderList orderList) => orderList.GetNext();

            public Order GetFirstOrder() => new("o1");

            [Lookup]
            [Internal]
            public Customer? GetCustomerById(string id) => new(id);

            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);
        }

        public sealed class OrderList
        {
            private int _calls;

            public List<Order> GetNext()
                => (Interlocked.Increment(ref _calls) % 6) switch
                {
                    1 => [new("o1"), new("o2"), new("o3")],
                    2 => [new("o2"), new("o3"), new("o1")],
                    3 => [new("o3"), new("o1"), new("o2")],
                    4 => [new("o1"), new("o3"), new("o2")],
                    5 => [new("o3"), new("o2"), new("o1")],
                    _ => [new("o2"), new("o1"), new("o3")]
                };
        }

        [InterfaceType("Person")]
        public interface IPerson
        {
            string Id { get; }
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            [Shareable]
            public Customer? GetCustomer() => new($"c{Id[1..]}");
        }

        [EntityKey("id")]
        public sealed record Customer(string Id) : IPerson
        {
            public Address? Address => new($"d{Id[1..]}");

            public IPerson? GetBoss() => Id is "c3" ? new Company("m3") : new Customer(Id);
        }

        public sealed record Company(string Id) : IPerson;

        [EntityKey("id")]
        public sealed record Address(string Id);
    }

    // The factor of customer cN is N * 7.
    public static class Tariffs
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Customer? GetCustomerById(string id) => new(id);

            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Customer(string Id)
        {
            public int? Factor => GetNumber(Id) * 7;
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public int? GetTariff([Require("zone")] int? zone) => (GetNumber(Id) * 100) + zone;
        }
    }

    public static class Seals
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderByBadge([Is("customer.badge")] string? badge) => new(new Customer(badge));
        }

        public sealed record Order([property: Shareable] Customer? Customer)
        {
            public string? Seal => $"seal {Customer!.Badge}";
        }

        public sealed record Customer([property: Shareable] string? Badge);
    }

    private static int GetNumber(string id) => int.Parse(id[1..]);
}
