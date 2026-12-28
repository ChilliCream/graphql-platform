using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireProvidedNestedFieldBelowTypeConditionTests : FusionTestBase
{
    private static readonly Uri s_url = new("http://localhost:5000/graphql");

    [Fact]
    public async Task Require_Should_ReadSizeOfOwnPart_When_ProvidedBelowTypeConditionsAndListOrderChanges()
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateCompositeSchemaAsync(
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
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { sku holder { sku holderCost } } } }");

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, orderList.Calls);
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

    // orders lists the orders 1, 2 and 3 in a different order on every call. The item sN of order N is
    // held by the crate cN, and the item s3 by the bag b3. The holder provides the size of its part.
    public static class Orders
    {
        public sealed class Query
        {
            public List<Order> GetOrders([Service] OrderList orderList) => orderList.GetNext();
        }

        public sealed class OrderList
        {
            private int _calls;

            public int Calls => Volatile.Read(ref _calls);

            public List<Order> GetNext()
                => (Interlocked.Increment(ref _calls) % 3) switch
                {
                    1 => [new(1), new(2), new(3)],
                    2 => [new(2), new(3), new(1)],
                    _ => [new(3), new(1), new(2)]
                };
        }

        public sealed record Order(int Nr)
        {
            public Item? GetItem() => new($"s{Nr}");
        }

        public sealed record Item(string Sku)
        {
            [Provides("... on Crate { part { size } } ... on Bag { part { size } }")]
            public IHolder? GetHolder()
                => GetNumber(Sku) == 3 ? new Bag("b3") : new Crate($"c{GetNumber(Sku)}");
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
            public CratePart? GetPart() => new($"pc{GetNumber(Sku)}");
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IHolder
        {
            [ExternalField]
            public BagPart? GetPart() => new($"pb{GetNumber(Sku)}");
        }

        [EntityKey("id")]
        public sealed record CratePart(string Id)
        {
            [ExternalField]
            public int GetSize() => GetPartNumber(Id) + 20;
        }

        [EntityKey("id")]
        public sealed record BagPart(string Id)
        {
            [ExternalField]
            public int? GetSize() => GetPartNumber(Id) + 20;
        }
    }

    // shipping returns each cost with the key of its object and the size that it was computed from.
    public static class Shipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Bag? GetBagBySku(string sku) => new(sku);
        }

        [InterfaceType("Holder")]
        public interface IHolder
        {
            string? GetHolderCost(int? size);
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IHolder
        {
            public string? GetHolderCost([Require("part.size")] int? size) => $"{Sku}:{size}";
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IHolder
        {
            public string? GetHolderCost([Require("part.size")] int? size) => $"{Sku}:{size}";
        }
    }

    // inventory serves the size 10 + N of the crate part pcN and the bag part pbN, orders provides 20 + N.
    public static class Inventory
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public CratePart? GetCratePartById(string id) => new(id);

            [Lookup]
            [Internal]
            public BagPart? GetBagPartById(string id) => new(id);

            [Lookup]
            [Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Bag? GetBagBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku)
        {
            public CratePart? Part => new($"pc{GetNumber(Sku)}");
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku)
        {
            public BagPart? Part => new($"pb{GetNumber(Sku)}");
        }

        [EntityKey("id")]
        public sealed record CratePart(string Id)
        {
            public int Size => GetPartNumber(Id) + 10;
        }

        [EntityKey("id")]
        public sealed record BagPart(string Id)
        {
            public int? Size => GetPartNumber(Id) + 10;
        }
    }

    private static int GetNumber(string sku) => int.Parse(sku[1..]);

    private static int GetPartNumber(string id) => int.Parse(id[2..]);
}
