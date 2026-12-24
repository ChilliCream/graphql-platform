using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireNextToSelectedObjectTests : FusionTestBase
{
    [Fact]
    public async Task Require_Should_ReturnCustomerAndPriceOfEachOrder_When_ClientSelectsTheRequiredObject()
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                customer {
                  id
                }
                price
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnCustomerAndPriceOfEachOrder_When_ClientSelectsMoreOfTheRequiredObject()
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                customer {
                  id
                  name
                }
                price
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_CreateOrdersOnce_When_ClientSelectsTheRequiredObjectBelowMutation()
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            mutation {
              createOrders {
                id
                customer {
                  id
                }
                price
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Require_Should_ReturnPriceOfEachOrder_When_RequiredObjectOfClientIsConditional(bool include)
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($a: Boolean!) {
              orders {
                id
                customer @include(if: $a) {
                  id
                }
                price
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = include });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: include ? "Included" : "Excluded");
        Assert.Equal(1, orderList.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Require_Should_ReturnCustomerOfEachOrder_When_RequiringFieldIsConditional(bool include)
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($a: Boolean!) {
              orders {
                id
                customer {
                  id
                }
                price @include(if: $a)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = include });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: include ? "Included" : "Excluded");
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnCustomerAndPriceOfEachOrder_When_OrdersAreInAListOfLists()
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orderGroups {
                id
                customer {
                  id
                }
                price
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnCustomerAndPriceOfEachOrder_When_OrdersAreInTheEventOfASubscription()
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            subscription {
              onOrdersCreated {
                id
                customer {
                  id
                }
                price
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(2, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnCustomerAndPriceOfEachOrder_When_OrdersAreDeferred()
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              ... @defer {
                orders {
                  id
                  customer {
                    id
                  }
                  price
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
        Assert.Equal(1, orderList.Calls);
    }

    private Task<Gateway> CreateGatewayAsync(Shop.OrderList orderList)
        => CreateCompositeSchemaAsync(
            [
                ("a", CreateSourceSchema("a", b => b.AddQueryType<Pricing.Query>())),
                ("b", CreateSourceSchema(
                    "b",
                    b => b
                        .AddQueryType<Shop.Query>()
                        .AddMutationType<Shop.Mutation>()
                        .AddSubscriptionType<Shop.Subscription>(),
                    configureServices: services => services.AddSingleton(orderList)))
            ],
            enableGlobalObjectIdentification: false);

    // The discount of customer cN is N * 10 and the price of order oN is N * 100 + discount.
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
            public int GetPrice([Require("customer.discount")] int? discount)
                => discount is null ? -1 : (int.Parse(Id[1..]) * 100) + discount.Value;
        }

        [EntityKey("id")]
        public sealed record Customer(string Id)
        {
            public int Discount => int.Parse(Id[1..]) * 10;
        }
    }

    // Order oN belongs to customer cN. Every call returns o1, o2 and o3 in another order.
    public static class Shop
    {
        public sealed class Query
        {
            public List<Order> GetOrders([Service] OrderList orderList) => orderList.GetNext();

            public List<List<Order>> GetOrderGroups([Service] OrderList orderList)
            {
                var orders = orderList.GetNext();
                return [[orders[0], orders[1]], [orders[2]]];
            }
        }

        public sealed class Mutation
        {
            public List<Order> CreateOrders([Service] OrderList orderList) => orderList.GetNext();
        }

        public sealed class Subscription
        {
            public async IAsyncEnumerable<List<Order>> OnOrdersCreatedStream([Service] OrderList orderList)
            {
                yield return orderList.GetNext();

                await Task.Yield();
                yield return orderList.GetNext();
            }

            [Subscribe(With = nameof(OnOrdersCreatedStream))]
            public List<Order> OnOrdersCreated([EventMessage] List<Order> orders) => orders;
        }

        public sealed class OrderList
        {
            private int _calls;

            public int Calls => _calls;

            public List<Order> GetNext()
                => (Interlocked.Increment(ref _calls) % 3) switch
                {
                    1 => [new("o1"), new("o2"), new("o3")],
                    2 => [new("o2"), new("o3"), new("o1")],
                    _ => [new("o3"), new("o1"), new("o2")]
                };
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public Customer? GetCustomer() => new($"c{Id[1..]}");
        }

        [EntityKey("id")]
        public sealed record Customer(string Id)
        {
            public string Name => $"Customer {Id[1..]}";
        }
    }
}
