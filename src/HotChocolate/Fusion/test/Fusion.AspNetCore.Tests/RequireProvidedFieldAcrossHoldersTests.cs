using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireProvidedFieldAcrossHoldersTests : FusionTestBase
{
    private static readonly Uri s_url = new("http://localhost:5000/graphql");

    [Fact]
    public async Task Require_Should_ReturnNullItem_When_NonNullProvidedFieldFailsNextToHolderReader()
    {
        // arrange
        var orderList = new Orders.OrderList { FailingSku = "s2" };
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                item {
                  sku
                  shippingCost
                  holder {
                    sku
                    holderCost
                  }
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReadWeightOfOwnItem_When_ContextReaderIsSelectedAndListOrderChanges()
    {
        // arrange
        var orderList = new Orders.OrderList { ChangesOrder = true };
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                item {
                  sku
                  shippingCost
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
    }

    private Task<Gateway> CreateGatewayAsync(Orders.OrderList orderList)
        => CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b.AddQueryType<Orders.Query>().AddType<Orders.Crate>().AddType<Orders.Bag>(),
                    configureServices: services => services.AddSingleton(orderList))),
                ("shipping", CreateSourceSchema(
                    "shipping",
                    b => b.AddQueryType<Shipping.Query>().AddType<Shipping.IHolder>())),
                ("inventory", CreateSourceSchema("inventory", b => b.AddQueryType<Inventory.Query>()))
            ],
            enableGlobalObjectIdentification: false);

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    // orders lists the orders of the items s1, s2 and s3. The item sN is in the crate cN. The weight of
    // the failing item throws.
    public static class Orders
    {
        public sealed class Query
        {
            public List<Order> GetOrders([Service] OrderList orderList) => orderList.GetNext();
        }

        public sealed class OrderList
        {
            private int _calls;

            public string? FailingSku { get; init; }

            public bool ChangesOrder { get; init; }

            public List<Order> GetNext()
                => (ChangesOrder ? Interlocked.Increment(ref _calls) % 3 : 1) switch
                {
                    1 => [new(1), new(2), new(3)],
                    2 => [new(2), new(3), new(1)],
                    _ => [new(3), new(1), new(2)]
                };

            public int GetWeight(string sku)
                => sku == FailingSku
                    ? throw new GraphQLException($"The weight of {sku} is not available.")
                    : RequireProvidedFieldAcrossHoldersTests.GetWeight(sku);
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
            public int GetWeight([Service] OrderList orderList) => orderList.GetWeight(Sku);

            [Provides("... on Crate { weight } ... on Bag { weight }")]
            public IHolder? GetHolder() => new Crate($"c{GetNumber(Sku)}");
        }

        [InterfaceType("Holder")]
        public interface IHolder
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IHolder
        {
            [ExternalField]
            public int GetWeight([Service] OrderList orderList) => orderList.GetWeight(Sku);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IHolder
        {
            [ExternalField]
            public int GetWeight([Service] OrderList orderList) => orderList.GetWeight(Sku);
        }
    }

    // inventory serves the weight N of the item sN and the weight 100 + N of the crate cN and the bag bN.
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

            [Lookup]
            [Internal]
            public Bag? GetBagBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public int Weight => GetWeight(Sku);
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku)
        {
            public int Weight => GetWeight(Sku);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku)
        {
            public int Weight => GetWeight(Sku);
        }
    }

    // shipping returns each cost with the key of its object and the weight that it was computed from.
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
            public Bag? GetBagBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Part? GetPartById(string id) => new(id);
        }

        [InterfaceType("Holder")]
        public interface IHolder
        {
            Part? Part { get; }

            string? GetHolderCost(int? weight);
        }

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Item(string Sku)
        {
            public string? GetShippingCost([Require("weight")] int weight) => $"{Sku}:{weight}";
        }

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Crate(string Sku) : IHolder
        {
            public Part? Part => new($"p{GetNumber(Sku)}");

            public string? GetHolderCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IHolder
        {
            public Part? Part => new($"p{GetNumber(Sku)}");

            public string? GetHolderCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }

        [EntityKey("id")]
        public sealed record Part(string Id)
        {
            public string? GetPartCost([Require("$box.weight")] int weight) => $"{Id}:{weight}";
        }
    }

    private static int GetWeight(string sku) => GetNumber(sku) + (sku[0] == 's' ? 0 : 100);

    private static int GetNumber(string id) => int.Parse(id[1..]);
}
