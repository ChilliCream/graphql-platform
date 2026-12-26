using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireProvidedFieldThroughContextTests : FusionTestBase
{
    private static readonly Uri s_url = new("http://localhost:5000/graphql");

    [Fact]
    public async Task Require_Should_ReadProvidedFieldWithParent_When_ItReadsThroughContext()
    {
        // arrange
        var orderList = new Orders.OrderList(failingSku: null);
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                item {
                  part {
                    partCost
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

    [Fact]
    public async Task Require_Should_KeepAllItems_When_ProvidedFieldFailsAndContextReaderIsExcluded()
    {
        // arrange
        var orderList = new Orders.OrderList(failingSku: "s2");
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query ($withCost: Boolean!) {
              orders {
                item {
                  sku
                  part {
                    id
                    partCost @include(if: $withCost)
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["withCost"] = false });

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(0, orderList.WeightReads);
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

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    // orders lists the orders of the items s1, s2 and s3 in another order on every call, and serves
    // the weight N of the item sN only where it provides it. The weight of the failing item throws.
    public static class Orders
    {
        public sealed class Query
        {
            public List<Order> GetOrders([Service] OrderList orderList) => orderList.GetNext();
        }

        public sealed class OrderList(string? failingSku)
        {
            private int _calls;
            private int _weightReads;

            public int Calls => _calls;

            public int WeightReads => _weightReads;

            public List<Order> GetNext()
                => (Interlocked.Increment(ref _calls) % 3) switch
                {
                    1 => [new(1), new(2), new(3)],
                    2 => [new(2), new(3), new(1)],
                    _ => [new(3), new(1), new(2)]
                };

            public int GetWeight(string sku)
            {
                Interlocked.Increment(ref _weightReads);

                return sku == failingSku
                    ? throw new GraphQLException($"The weight of {sku} is not available.")
                    : GetNumber(sku);
            }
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
        }
    }

    // inventory serves the weight N of the item sN.
    public static class Inventory
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public int Weight => GetNumber(Sku);
        }
    }

    // shipping serves the part pN of the item sN, and its cost 10 * N + the weight of the item.
    public static class Shipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Part? GetPartById(string id) => new(id);
        }

        [EntityKey("sku")]
        [Context("item")]
        public sealed record Item(string Sku)
        {
            public Part? Part => new($"p{GetNumber(Sku)}");
        }

        [EntityKey("id")]
        public sealed record Part(string Id)
        {
            public int? GetPartCost([Require("$item.weight")] int weight) => (10 * GetNumber(Id)) + weight;
        }
    }

    private static int GetNumber(string id) => int.Parse(id[1..]);
}
