using HotChocolate.ApolloFederation.Resolvers;
using HotChocolate.ApolloFederation.Types;
using HotChocolate.Execution.Configuration;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ShareableAttribute = HotChocolate.Types.Composite.ShareableAttribute;

namespace HotChocolate.Fusion;

public sealed class RequireOnInterfaceFieldTests : FusionTestBase
{
    private const string BoxCostQuery =
        """
        {
          orders {
            nr
            box {
              sku
              boxCost
            }
          }
        }
        """;

    [Fact]
    public async Task Require_Should_ReturnCostOfEachBox_When_TwoTypesImplementTheInterface()
    {
        // arrange
        var orderList = new OrderList();
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("orders", CreateOrdersSchema<TwoTypeOrders.Query>(orderList, b => b
                    .AddType<TwoTypeOrders.Crate>()
                    .AddType<TwoTypeOrders.Bag>())),
                ("shipping", CreateSourceSchema("shipping", b => b
                    .AddQueryType<TwoTypeShipping.Query>()
                    .AddType<TwoTypeShipping.IBox>()
                    .AddType<TwoTypeShipping.Crate>()
                    .AddType<TwoTypeShipping.Bag>()))
            ],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(BoxCostQuery);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnCostOfEachBox_When_OneTypeReadsTheRequiredFieldWithTwoLookups()
    {
        // arrange
        var orderList = new OrderList();
        using var gateway = await CreateGatewayAsync(
            orderList,
            CreateSourceSchema("shipping", b => b
                .AddQueryType<ThreeTypeShipping.Query>()
                .AddType<ThreeTypeShipping.IBox>()
                .AddType<ThreeTypeShipping.Crate>()
                .AddType<ThreeTypeShipping.Bag>()
                .AddType<ThreeTypeShipping.Tin>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(BoxCostQuery);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Require_Should_ReturnCostOfEachBox_When_FieldIsIncludedByVariable(bool include)
    {
        // arrange
        var orderList = new OrderList();
        using var gateway = await CreateGatewayAsync(
            orderList,
            CreateSourceSchema("shipping", b => b
                .AddQueryType<ThreeTypeShipping.Query>()
                .AddType<ThreeTypeShipping.IBox>()
                .AddType<ThreeTypeShipping.Crate>()
                .AddType<ThreeTypeShipping.Bag>()
                .AddType<ThreeTypeShipping.Tin>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($x: Boolean!) {
              orders {
                nr
                box {
                  sku
                  boxCost @include(if: $x)
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["x"] = include });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: include ? "Included" : "Excluded");
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnCostOfEachBox_When_RequiringSourceSchemaIsApolloFederation()
    {
        // arrange
        var orderList = new OrderList();
        using var gateway = await CreateGatewayAsync(
            orderList,
            CreateSourceSchema("shipping", b => b
                .AddApolloFederation()
                .AddQueryType<ApolloShipping.Query>(d => d.Name("Query"))
                .AddType<ApolloShipping.IBox>()
                .AddType<ApolloShipping.Crate>()
                .AddType<ApolloShipping.Bag>()
                .AddType<ApolloShipping.Tin>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(BoxCostQuery);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnCostOfEachBox_When_InterfaceDeclaresTheRequiredField()
    {
        // arrange
        var orderList = new OrderList();
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("orders", CreateOrdersSchema<DeclaredFieldOrders.Query>(orderList, b => b
                    .AddType<DeclaredFieldOrders.Crate>()
                    .AddType<DeclaredFieldOrders.Bag>())),
                ("shipping", CreateSourceSchema("shipping", b => b
                    .AddQueryType<TwoTypeShipping.Query>()
                    .AddType<TwoTypeShipping.IBox>()
                    .AddType<TwoTypeShipping.Crate>()
                    .AddType<TwoTypeShipping.Bag>()))
            ],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(BoxCostQuery);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnCostOfEachBox_When_RequiredFieldIsOwnedByAnotherSourceSchema()
    {
        // arrange
        var orderList = new OrderList();
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("orders", CreateOrdersSchema<LookupOrders.Query>(orderList, b => b.AddType<LookupOrders.Crate>())),
                ("inventory", CreateSourceSchema("inventory", b => b.AddQueryType<LookupInventory.Query>())),
                ("shipping", CreateSourceSchema("shipping", b => b
                    .AddQueryType<LookupShipping.Query>()
                    .AddType<LookupShipping.IBox>()
                    .AddType<LookupShipping.Crate>()))
            ],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(BoxCostQuery);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnCostOfEachBox_When_AnotherSourceSchemaDeclaresTheRequiredFieldOnTheInterface()
    {
        // arrange
        var orderList = new OrderList();
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("orders", CreateOrdersSchema<SharedWeightOrders.Query>(orderList, b => b
                    .AddType<SharedWeightOrders.Crate>()
                    .AddType<SharedWeightOrders.Bag>())),
                ("catalog", CreateSourceSchema("catalog", b => b
                    .AddQueryType<Catalog.Query>()
                    .AddType<Catalog.IBox>()
                    .AddType<Catalog.Crate>()
                    .AddType<Catalog.Bag>())),
                ("shipping", CreateSourceSchema("shipping", b => b
                    .AddQueryType<TwoTypeShipping.Query>()
                    .AddType<TwoTypeShipping.IBox>()
                    .AddType<TwoTypeShipping.Crate>()
                    .AddType<TwoTypeShipping.Bag>()))
            ],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(BoxCostQuery);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    private Task<Gateway> CreateGatewayAsync(OrderList orderList, TestServer shipping)
        => CreateCompositeSchemaAsync(
            [
                ("orders", CreateOrdersSchema<ThreeTypeOrders.Query>(orderList, b => b
                    .AddType<ThreeTypeOrders.Crate>()
                    .AddType<ThreeTypeOrders.Bag>()
                    .AddType<ThreeTypeOrders.Tin>())),
                ("inventory", CreateSourceSchema("inventory", b => b.AddQueryType<ThreeTypeInventory.Query>())),
                ("shipping", shipping)
            ],
            enableGlobalObjectIdentification: false);

    private TestServer CreateOrdersSchema<TQuery>(
        OrderList orderList,
        Action<IRequestExecutorBuilder> configure)
        where TQuery : class
        => CreateSourceSchema(
            "orders",
            b =>
            {
                b.AddQueryType<TQuery>();
                configure(b);
            },
            configureServices: services => services.AddSingleton(orderList));

    private static string Cost(string sku, int? weight) => $"{sku}:{weight}";

    // The root list comes back in another order on every call.
    public sealed class OrderList
    {
        private int _calls;

        public int Calls => _calls;

        public int[] GetNext()
            => (Interlocked.Increment(ref _calls) % 3) switch
            {
                1 => [1, 2, 3],
                2 => [2, 3, 1],
                _ => [3, 1, 2]
            };
    }

    // Order 1 has the crate c1, order 2 the bag b2 and order 3 the crate c3. The weight of a crate
    // is 100 plus its number and the weight of a bag is 200 plus its number.
    public static class TwoTypeOrders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderList orderList)
                => [.. orderList.GetNext().Select(nr => new Order(nr))];
        }

        public sealed record Order(int Nr)
        {
            public IBox? Box => Nr == 2 ? new Bag("b2") : new Crate($"c{Nr}");
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            public int? Weight => 100 + int.Parse(Sku[1..]);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public int? Weight => 200 + int.Parse(Sku[1..]);
        }
    }

    // The interface declares the weight.
    public static class DeclaredFieldOrders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderList orderList)
                => [.. orderList.GetNext().Select(nr => new Order(nr))];
        }

        public sealed record Order(int Nr)
        {
            public IBox? Box => Nr == 2 ? new Bag("b2") : new Crate($"c{Nr}");
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string Sku { get; }

            int? Weight { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            public int? Weight => 100 + int.Parse(Sku[1..]);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public int? Weight => 200 + int.Parse(Sku[1..]);
        }
    }

    // Order 3 has the tin t3, which has no weight in orders.
    public static class ThreeTypeOrders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderList orderList)
                => [.. orderList.GetNext().Select(nr => new Order(nr))];
        }

        public sealed record Order(int Nr)
        {
            public IBox? Box
                => Nr switch
                {
                    1 => new Crate("c1"),
                    2 => new Bag("b2"),
                    _ => new Tin("t3")
                };
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            public int? Weight => 100 + int.Parse(Sku[1..]);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public int? Weight => 200 + int.Parse(Sku[1..]);
        }

        [EntityKey("sku")]
        public sealed record Tin(string Sku) : IBox;
    }

    public static class ThreeTypeInventory
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Tin? GetTinBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Tin(string Sku)
        {
            public int? Weight => 300 + int.Parse(Sku[1..]);
        }
    }

    // The orders source schema owns the weight, its interface does not declare it.
    public static class SharedWeightOrders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderList orderList)
                => [.. orderList.GetNext().Select(nr => new Order(nr))];
        }

        public sealed record Order(int Nr)
        {
            public IBox? Box => Nr == 2 ? new Bag("b2") : new Crate($"c{Nr}");
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            [Shareable]
            public int? Weight => 100 + int.Parse(Sku[1..]);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            [Shareable]
            public int? Weight => 200 + int.Parse(Sku[1..]);
        }
    }

    // The interface declares the weight, which the orders source schema owns as well.
    public static class Catalog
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
            int? Weight { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            [Shareable]
            public int? Weight => 900;
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            [Shareable]
            public int? Weight => 900;
        }
    }

    // The orders source schema has no weight, the inventory source schema owns it.
    public static class LookupOrders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderList orderList)
                => [.. orderList.GetNext().Select(nr => new Order(nr))];
        }

        public sealed record Order(int Nr)
        {
            public IBox? Box => new Crate($"c{Nr}");
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox;
    }

    public static class LookupInventory
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku)
        {
            public int? Weight => 100 + int.Parse(Sku[1..]);
        }
    }

    public static class LookupShipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string? BoxCost { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            string? IBox.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => Cost(Sku, weight);
        }
    }

    public static class TwoTypeShipping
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
            string? BoxCost { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            string? IBox.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => Cost(Sku, weight);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            string? IBox.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => Cost(Sku, weight);
        }
    }

    public static class ThreeTypeShipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Bag? GetBagBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Tin? GetTinBySku(string sku) => new(sku);
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string? BoxCost { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            string? IBox.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => Cost(Sku, weight);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            string? IBox.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => Cost(Sku, weight);
        }

        [EntityKey("sku")]
        public sealed record Tin(string Sku) : IBox
        {
            string? IBox.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => Cost(Sku, weight);
        }
    }

    public static class ApolloShipping
    {
        public sealed class Query;

        [InterfaceType("Box")]
        public interface IBox
        {
            string? BoxCost { get; }
        }

        [GraphQLName("Crate")]
        [Key("sku")]
        public sealed class Crate : IBox
        {
            public required string Sku { get; init; }

            [External]
            public int? Weight { get; set; }

            string? IBox.BoxCost => null;

            [Requires("weight")]
            public string? GetBoxCost() => Cost(Sku, Weight);

            [ReferenceResolver]
            public static Crate ResolveReference(string sku) => new() { Sku = sku };
        }

        [GraphQLName("Bag")]
        [Key("sku")]
        public sealed class Bag : IBox
        {
            public required string Sku { get; init; }

            [External]
            public int? Weight { get; set; }

            string? IBox.BoxCost => null;

            [Requires("weight")]
            public string? GetBoxCost() => Cost(Sku, Weight);

            [ReferenceResolver]
            public static Bag ResolveReference(string sku) => new() { Sku = sku };
        }

        [GraphQLName("Tin")]
        [Key("sku")]
        public sealed class Tin : IBox
        {
            public required string Sku { get; init; }

            [External]
            public int? Weight { get; set; }

            string? IBox.BoxCost => null;

            [Requires("weight")]
            public string? GetBoxCost() => Cost(Sku, Weight);

            [ReferenceResolver]
            public static Tin ResolveReference(string sku) => new() { Sku = sku };
        }
    }
}
