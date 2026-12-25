using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireTypedPathSharedRequestTests : FusionTestBase
{
    [Fact]
    public async Task Require_Should_ReturnPriceOfEveryOrder_When_QuerySelectsFieldWithTypedPath()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                holderPrice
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
        Assert.Equal(1, orders.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnPriceOfEveryOrder_When_MutationSelectsFieldWithTypedPath()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            mutation {
              createOrders {
                id
                holderPrice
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
        Assert.Equal(1, orders.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnPriceOfEveryOrder_When_SubscriptionSelectsFieldWithTypedPath()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            subscription {
              onOrdersCreated {
                id
                holderPrice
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
        Assert.Equal(2, orders.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnPriceOfEveryOrder_When_OrdersAreInANullableList()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              nullableOrders {
                id
                holderPrice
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
        Assert.Equal(1, orders.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnPriceOfEveryOrder_When_OrdersAreInAListOfLists()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orderGroups {
                id
                holderPrice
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
        Assert.Equal(1, orders.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Require_Should_ReturnPriceOfEveryOrder_When_FieldWithTypedPathIsConditional(bool include)
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($include: Boolean!) {
              orders {
                id
                price
                holderPrice @include(if: $include)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["include"] = include });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: include ? "Included" : "Excluded");
        Assert.Equal(1, orders.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnNoteOfEveryOrder_When_FieldWithoutRequirementIsNextToTypedPath()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                holderPrice
                note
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
        Assert.Equal(1, orders.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnPriceForEachHolderType_When_TwoFieldsHaveDifferentTypeConditions()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                customerPrice: holderPrice
                companyPrice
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
        Assert.Equal(1, orders.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnTariffOfEveryOrder_When_RequirementIsReadFromSchemaOfTypedPath()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                holderPrice
                tariff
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
        Assert.Equal(1, orders.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnTariffOfEveryOrder_When_TariffIsDeferred()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                holderPrice
                ... @defer {
                  tariff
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
        Assert.Equal(1, orders.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnPriceOfEveryOrder_When_OrdersAreDeferredAtTheOperationRoot()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              ... @defer {
                orders {
                  id
                  holderPrice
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
        Assert.Equal(1, orders.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnPricesOfOtherOrder_When_BothFieldsAreExcludedForFirstOrder()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($include: Boolean!) {
              firstOrder {
                id
                price @include(if: $include)
                holderPrice @include(if: $include)
              }
              other: firstOrder {
                id
                price
                holderPrice
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["include"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReturnPriceOfOtherOrder_When_FragmentWithTypedPathIsExcluded()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($include: Boolean!) {
              firstOrder {
                id
                ... @include(if: $include) {
                  holderPrice
                  price
                }
              }
              other: firstOrder {
                id
                price
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["include"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReturnReceiptOfOtherOrder_When_FragmentWithTypedPathIsExcluded()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($include: Boolean!) {
              firstOrder {
                id
                ... @include(if: $include) {
                  price
                  receipt {
                    text
                  }
                }
              }
              other: firstOrder {
                id
                receipt {
                  text
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["include"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReturnTariffOfOtherOrder_When_FragmentWithTypedPathIsExcluded()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($include: Boolean!) {
              firstOrder {
                id
                ... @include(if: $include) {
                  tariff
                  holderPrice
                }
              }
              other: firstOrder {
                id
                tariff
                holderPrice
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["include"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_NotRequestFieldWithTypedPath_When_ItsFragmentIsExcluded()
    {
        // arrange
        var orders = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($include: Boolean!) {
              orders {
                id
                holder {
                  ... on Customer {
                    discount
                  }
                }
                ... @include(if: $include) {
                  note
                  holderPrice
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["include"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orders.Calls);
    }

    private Task<Gateway> CreateGatewayAsync(Orders.OrderList orders)
        => CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b
                        .AddQueryType<Orders.Query>()
                        .AddMutationType<Orders.Mutation>()
                        .AddSubscriptionType<Orders.Subscription>()
                        .AddType<Orders.Customer>()
                        .AddType<Orders.Company>(),
                    configureServices: services => services.AddSingleton(orders))),
                ("prices", CreateSourceSchema(
                    "prices",
                    b => b.AddQueryType<Prices.Query>().AddType<Prices.Company>())),
                ("tariffs", CreateSourceSchema("tariffs", b => b.AddQueryType<Tariffs.Query>()))
            ],
            enableGlobalObjectIdentification: false);

    public static class Orders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderList orders) => orders.GetNext();

            public Order GetFirstOrder() => new("o1");

            public Order?[] GetNullableOrders([Service] OrderList orders) => orders.GetNext();

            public Order[][] GetOrderGroups([Service] OrderList orders)
            {
                var next = orders.GetNext();

                return [[next[0], next[1]], [next[2]]];
            }

            [Lookup, Internal]
            public Customer? GetCustomerById(string id) => new(id);
        }

        public sealed class Mutation
        {
            public Order[] CreateOrders([Service] OrderList orders) => orders.GetNext();
        }

        public sealed class Subscription
        {
            public async IAsyncEnumerable<Order[]> SubscribeToOrders([Service] OrderList orders)
            {
                yield return orders.GetNext();
                await Task.Yield();
                yield return orders.GetNext();
            }

            [Subscribe(With = nameof(SubscribeToOrders))]
            public Order[] OnOrdersCreated([EventMessage] Order[] orders) => orders;
        }

        public sealed class OrderList
        {
            private int _calls;

            public int Calls => _calls;

            public Order[] GetNext()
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
            public Customer Customer => new("c" + Id[1..]);

            public IHolder Holder => Id == "o2" ? new Company("m2") : new Customer("c" + Id[1..]);
        }

        [InterfaceType("Holder")]
        public interface IHolder
        {
            string Id { get; }
        }

        [EntityKey("id")]
        public sealed record Customer(string Id) : IHolder;

        public sealed record Company(string Id) : IHolder
        {
            public int Rate => 29;
        }
    }

    public static class Prices
    {
        public sealed class Query
        {
            [Lookup, Internal]
            public Order? GetOrderById(string id) => new(id);

            [Lookup, Internal]
            public Customer? GetCustomerById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public string? Note => "Note of " + Id;

            public int? Zone => GetNumber(Id) + 30;

            public int? GetPrice([Require("customer.discount")] int discount)
                => (GetNumber(Id) * 100) + discount;

            public int? GetHolderPrice([Require("holder<Customer>.discount")] int discount)
                => (GetNumber(Id) * 100) + discount;

            public Receipt? GetReceipt([Require("holder<Customer>.discount")] int discount)
                => new("Receipt of " + Id + " with discount " + discount);

            public int? GetCompanyPrice([Require("holder<Company>.rate")] int rate)
                => (GetNumber(Id) * 100) + rate;
        }

        [EntityKey("id")]
        public sealed record Customer(string Id)
        {
            public int Discount => GetNumber(Id) * 10;
        }

        public sealed record Receipt(string Text);

        public sealed record Company
        {
            [ExternalField]
            public int Rate => 0;
        }
    }

    public static class Tariffs
    {
        public sealed class Query
        {
            [Lookup, Internal]
            public Order? GetOrderById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public int? GetTariff([Require("zone")] int? zone) => (GetNumber(Id) * 100) + zone;
        }
    }

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    private static int GetNumber(string id) => int.Parse(id[1..]);
}
