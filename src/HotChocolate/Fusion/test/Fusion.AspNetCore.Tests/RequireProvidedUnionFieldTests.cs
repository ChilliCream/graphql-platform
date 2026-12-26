using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireProvidedUnionFieldTests : FusionTestBase
{
    private static readonly Uri s_url = new("http://localhost:5000/graphql");

    [Fact]
    public async Task Require_Should_KeepOtherHolders_When_ProvidedWeightOfOneFailsAndListOrderChanges()
    {
        // arrange
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b.AddQueryType<Orders.Query>().AddType<Orders.Crate>().AddType<Orders.Bag>(),
                    configureServices: services => services.AddSingleton<Orders.OrderList>())),
                ("shipping", CreateSourceSchema(
                    "shipping",
                    b => b.AddQueryType<Shipping.Query>().AddType<Shipping.IHolder>())),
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
                    ... on Crate {
                      weight
                      part {
                        partCost
                      }
                    }
                    ... on Bag {
                      part {
                        partCost
                      }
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

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    // orders lists the orders of the items s1, s2 and s3 in another order on every call. The item sN is in
    // the crate cN. The weight of c2 throws.
    public static class Orders
    {
        public sealed class Query
        {
            public List<Order> GetOrders([Service] OrderList orderList) => orderList.GetNext();
        }

        public sealed class OrderList
        {
            private int _calls;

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
            public int GetWeight() => RequireProvidedUnionFieldTests.GetWeight(Sku);

            [Provides("... on Crate { weight }")]
            public IHolder? GetHolder() => new Crate($"c{GetNumber(Sku)}");
        }

        [UnionType("Holder")]
        public interface IHolder;

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IHolder
        {
            [ExternalField]
            public int GetWeight()
                => Sku == "c2"
                    ? throw new GraphQLException("The weight of c2 is not available.")
                    : RequireProvidedUnionFieldTests.GetWeight(Sku);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IHolder;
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
            public int Weight => GetWeight(Sku);
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku)
        {
            public int Weight => GetWeight(Sku);
        }
    }

    // shipping returns each cost with the key of its part and the weight that it was computed from.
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

        [UnionType("Holder")]
        public interface IHolder;

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Item(string Sku)
        {
            public string? Name => $"name {Sku}";
        }

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Crate(string Sku) : IHolder
        {
            public Part? Part => new($"p{GetNumber(Sku)}");
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IHolder
        {
            public Part? Part => new($"p{GetNumber(Sku)}");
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
