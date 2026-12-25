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
    public async Task Require_Should_KeepAllItems_When_ProvidedFieldOfOuterContextFails()
    {
        // arrange
        // Only the weight of the item s2 fails, and every part reads the weight of its crate.
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b.AddQueryType<Orders.Query>().AddType<Orders.Crate>().AddType<Orders.Bag>())),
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

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    // orders lists the orders of the items s1, s2 and s3. The item sN is in the crate cN. orders
    // serves a weight only where it provides it, and the weight of the item s2 throws.
    public static class Orders
    {
        public sealed class Query
        {
            public List<Order> GetOrders() => [new(1), new(2), new(3)];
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
            public int GetWeight()
                => Sku == "s2"
                    ? throw new GraphQLException($"The weight of {Sku} is not available.")
                    : GetItemWeight(Sku);

            [Provides("... on Crate { weight }")]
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
            public int Weight => GetCrateWeight(Sku);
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
            public int Weight => GetItemWeight(Sku);
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku)
        {
            public int Weight => GetCrateWeight(Sku);
        }
    }

    // shipping serves the part pN of the crate cN. The cost of a part is the weight of its crate, or
    // the weight of the item when no crate holds the part.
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
        }

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Item(string Sku)
        {
            public string? Name => Sku;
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
            public int? GetPartCost([Require("$box.weight")] int weight) => weight;
        }
    }

    private static int GetItemWeight(string sku) => GetNumber(sku);

    private static int GetCrateWeight(string sku) => 100 + GetNumber(sku);

    private static int GetNumber(string id) => int.Parse(id[1..]);
}
