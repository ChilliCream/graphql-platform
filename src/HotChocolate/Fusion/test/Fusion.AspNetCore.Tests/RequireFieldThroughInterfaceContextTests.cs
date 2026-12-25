using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireFieldThroughInterfaceContextTests : FusionTestBase
{
    private static readonly Uri s_url = new("http://localhost:5000/graphql");

    [Fact]
    public async Task Require_Should_ReadWeightOfNearestContext_When_ListOrderChangesBetweenCalls()
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b.AddQueryType<Orders.Query>().AddType<Orders.Crate>().AddType<Orders.Bag>(),
                    configureServices: services => services.AddSingleton(orderList))),
                ("shipping", CreateSourceSchema("shipping", b => b.AddQueryType<Shipping.Query>())),
                ("inventory", CreateSourceSchema("inventory", b => b.AddQueryType<Inventory.Query>()))
            ],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                item {
                  sku
                  holder {
                    sku
                    part {
                      id
                      partCost
                    }
                  }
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

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    // orders lists the orders of the items s1, s2 and s3 in another order on every call. The item sN
    // is in the crate cN, or in the bag b2, and the holder has the part pN.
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
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            [ExternalField]
            public int? Weight => GetItemWeight(Sku);

            [Provides("... on Crate { weight }")]
            public IHolder? GetHolder()
                => GetNumber(Sku) == 2 ? new Bag("b2") : new Crate($"c{GetNumber(Sku)}");
        }

        [InterfaceType("Holder")]
        public interface IHolder
        {
            string Sku { get; }

            Part? Part { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IHolder
        {
            [ExternalField]
            public int? Weight => GetCrateWeight(Sku);

            public Part? Part => new($"p{GetNumber(Sku)}");
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IHolder
        {
            public Part? Part => new($"p{GetNumber(Sku)}");
        }

        [EntityKey("id")]
        public sealed record Part(string Id);
    }

    // inventory serves the weight N of the item sN and the weight 100 + N of the crate cN.
    public static class Inventory
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public int? Weight => GetItemWeight(Sku);
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku)
        {
            public int? Weight => GetCrateWeight(Sku);
        }
    }

    // shipping returns the weight of the crate that holds a part as its cost, or the weight of the
    // item when no crate holds it.
    public static class Shipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Part? GetPartById(string id) => new(id);
        }

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Item(string Sku)
        {
            public string? Name => Sku;
        }

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Crate(string Sku)
        {
            public string? Name => Sku;
        }

        [EntityKey("id")]
        public sealed record Part(string Id)
        {
            public int? GetPartCost([Require("$box.weight")] int? weight) => weight;
        }
    }

    private static int GetItemWeight(string sku) => GetNumber(sku);

    private static int GetCrateWeight(string sku) => 100 + GetNumber(sku);

    private static int GetNumber(string id) => int.Parse(id[1..]);
}
