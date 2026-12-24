using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;
using ExternalField = HotChocolate.Fusion.RequireProvidedFieldTests.ExternalFieldAttribute;

namespace HotChocolate.Fusion;

public sealed class RequireProvidedFieldBelowLookupTests : FusionTestBase
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Require_Should_ReadProvidedFieldWithParent_When_RequiringTypeHasNoLookup(bool withFee)
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b.AddQueryType<Orders.Query>(),
                    configureServices: services => services.AddSingleton(orderList))),
                ("shipping", CreateSourceSchema("shipping", b => b.AddQueryType<Shipping.Query>())),
                ("inventory", CreateSourceSchema("inventory", b => b.AddQueryType<Inventory.Query>()))
            ],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query ($withFee: Boolean!) {
              orders {
                item {
                  shippingCost
                  handlingFee @include(if: $withFee)
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["withFee"] = withFee });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: withFee ? "True" : "False");
        Assert.Equal(1, orderList.Calls);
    }

    // orders lists o1, o2 and o3 in another order on every call. Order oN has the item sN of weight N.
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
                    1 => [new("o1"), new("o2"), new("o3")],
                    2 => [new("o2"), new("o3"), new("o1")],
                    _ => [new("o3"), new("o1"), new("o2")]
                };
        }

        [EntityKey("id")]
        public sealed record Order([property: Shareable] string Id)
        {
            [Shareable]
            [Provides("weight")]
            public Item? GetItem() => new($"s{GetNumber(Id)}");
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            [ExternalField]
            public int? Weight => GetNumber(Sku);
        }
    }

    public static class Inventory
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public int? Weight => GetNumber(Sku);
        }
    }

    // shipping serves items only below their order, and computes the cost 10 * N + weight and the
    // handling fee 100 * N + weight of the item sN.
    public static class Shipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order([property: Shareable] string Id)
        {
            [Shareable]
            public Item? GetItem() => new($"s{GetNumber(Id)}");
        }

        public sealed record Item([property: Shareable] string Sku)
        {
            public int? GetShippingCost([Require("weight")] int? weight)
                => (10 * GetNumber(Sku)) + weight;

            public int? GetHandlingFee([Require("weight")] int? weight)
                => (100 * GetNumber(Sku)) + weight;
        }
    }

    private static int GetNumber(string id) => int.Parse(id[1..]);
}
