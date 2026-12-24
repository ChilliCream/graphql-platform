using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;
using ExternalField = HotChocolate.Fusion.RequireProvidedFieldTests.ExternalFieldAttribute;

namespace HotChocolate.Fusion;

public sealed class RequireProvidedFieldFailureTests : FusionTestBase
{
    private static readonly Uri s_url = new("http://localhost:5000/graphql");

    [Fact]
    public async Task Require_Should_KeepOtherItems_When_ProvidedFieldFailsForOneItem()
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                item {
                  sku
                  shippingCost
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Theory]
    [InlineData("item")]
    [InlineData("weighedItem")]
    [InlineData("strictItem")]
    public async Task Require_Should_KeepAllItems_When_ProvidedFieldFailsAndRequiringFieldIsExcluded(string field)
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            $$"""
            query ($withCost: Boolean!) {
              orders {
                {{field}} {
                  name
                  shippingCost @include(if: $withCost)
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["withCost"] = false });

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: field);
        Assert.Equal(1, orderList.Calls);
    }

    private Task<Gateway> CreateGatewayAsync(Orders.OrderList orderList)
        => CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b.AddQueryType<Orders.Query>(),
                    configureServices: services => services.AddSingleton(orderList))),
                ("shipping", CreateSourceSchema("shipping", b => b.AddQueryType<Shipping.Query>())),
                ("inventory", CreateSourceSchema("inventory", b => b.AddQueryType<Inventory.Query>()))
            ],
            enableGlobalObjectIdentification: false);

    // orders lists the orders 1, 2 and 3 in another order on every call. Order N has the items sN, and
    // the weight of s2 fails. The weight is nullable on Item and non-null on WeighedItem.
    public static class Orders
    {
        public sealed class Query
        {
            public List<Order> GetOrders([Service] OrderList orderList) => orderList.GetNext();
        }

        public sealed class OrderList
        {
            private int _calls;

            public int Calls => _calls;

            public List<Order> GetNext()
                => (Interlocked.Increment(ref _calls) % 3) switch
                {
                    1 => [new(1), new(2), new(3)],
                    2 => [new(2), new(3), new(1)],
                    _ => [new(3), new(1), new(2)]
                };
        }

        public sealed record Order([property: GraphQLIgnore] int Number)
        {
            [Provides("weight")]
            public Item? GetItem() => new($"s{Number}");

            [Provides("weight")]
            public WeighedItem? GetWeighedItem() => new($"s{Number}");

            [Provides("weight")]
            public WeighedItem GetStrictItem() => new($"s{Number}");
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            [ExternalField]
            public int? GetWeight() => GetWeightOrFail(Sku);
        }

        [EntityKey("sku")]
        public sealed record WeighedItem(string Sku)
        {
            [ExternalField]
            public int GetWeight() => GetWeightOrFail(Sku);
        }

        private static int GetWeightOrFail(string sku)
            => sku is "s2" ? throw new GraphQLException($"The weight of {sku} failed.") : GetNumber(sku);
    }

    public static class Inventory
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public WeighedItem? GetWeighedItemBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public int? Weight => GetNumber(Sku);
        }

        [EntityKey("sku")]
        public sealed record WeighedItem(string Sku)
        {
            public int Weight => GetNumber(Sku);
        }
    }

    // shipping computes the cost 10 * N + weight of the item sN.
    public static class Shipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public WeighedItem? GetWeighedItemBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public string? Name => $"name of {Sku}";

            public int? GetShippingCost([Require("weight")] int? weight)
                => (10 * GetNumber(Sku)) + weight;
        }

        [EntityKey("sku")]
        public sealed record WeighedItem(string Sku)
        {
            public string? Name => $"name of {Sku}";

            public int? GetShippingCost([Require("weight")] int weight)
                => (10 * GetNumber(Sku)) + weight;
        }
    }

    private static int GetNumber(string sku) => int.Parse(sku[1..]);
}
