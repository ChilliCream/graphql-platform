using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireConditionalFieldBelowRootListTests : FusionTestBase
{
    private static readonly Uri s_url = new("http://localhost:5000/graphql");

    [Fact]
    public async Task Require_Should_ReadTypeOfOwnItem_When_RequiringFieldIsIncludedByVariable()
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            "query($withCost: Boolean!) { orders { nr half { __typename sku boxCost @include(if: $withCost) } } }",
            variables: new Dictionary<string, object?> { ["withCost"] = true });

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, orderList.Calls);
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReadTypeOfOwnItem_When_RequiringFieldIsIncludedAndKeyIsNotSelected()
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            "query($withCost: Boolean!) { orders { nr half { __typename boxCost @include(if: $withCost) } } }",
            variables: new Dictionary<string, object?> { ["withCost"] = true });

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, orderList.Calls);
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
                    b => b.AddQueryType<Shipping.Query>().AddType<Shipping.IBox>())),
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

    // orders lists the orders 1, 2 and 3 in a different order on every call. The box of order 2 is the
    // bag b2, the box of order N is the crate cN otherwise. orders provides the weight of a crate only.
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
            [Provides("... on Crate { weight }")]
            public IBox? GetHalf() => Nr == 2 ? new Bag("b2") : new Crate($"c{Nr}");

            [Provides("... on Crate { weight } ... on Bag { weight }")]
            public IBox? GetBox() => GetHalf();
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            [ExternalField]
            public int? GetWeight() => GetNumber(Sku) + 100;
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            [ExternalField]
            public int? GetWeight() => GetNumber(Sku) + 200;
        }
    }

    // shipping returns each cost with the key of its box and the weight that it was computed from.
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

        [InterfaceType("Box")]
        public interface IBox
        {
            string? GetBoxCost(int? weight);
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            public string? GetBoxCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public string? GetBoxCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }
    }

    // inventory serves the weight 300 + N of the crate cN and 200 + N of the bag bN.
    public static class Inventory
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

        [EntityKey("sku")]
        public sealed record Crate(string Sku)
        {
            public int? Weight => GetNumber(Sku) + 300;
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku)
        {
            public int? Weight => GetNumber(Sku) + 200;
        }
    }

    private static int GetNumber(string sku) => int.Parse(sku[1..]);
}
