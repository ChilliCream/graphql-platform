using HotChocolate.ApolloFederation.Resolvers;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;
using Apollo = HotChocolate.ApolloFederation.Types;

namespace HotChocolate.Fusion;

public sealed class InterfaceTypeLookupRequirementTests : FusionTestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Requirement_Should_ResolveForEveryType_When_InterfaceFieldReturnsTypesWithOwnLookups(
        bool rotated)
    {
        // arrange
        var orders = new OrderList(rotated);
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b.AddQueryType<Orders.Query>().AddType<Orders.Crate>().AddType<Orders.Bag>(),
                    configureServices: s => s.AddSingleton(orders))),
                ("inventory", CreateSourceSchema(
                    "inventory",
                    b => b.AddQueryType<Inventory.Query>().AddType<Inventory.Crate>().AddType<Inventory.Bag>())),
                ("shipping", CreateSourceSchema(
                    "shipping",
                    b => b.AddQueryType<Shipping.Query>().AddType<Shipping.IBox>()))
            ],
            enableGlobalObjectIdentification: false);

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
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
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, orders.Calls);
        await MatchSnapshotAsync(gateway, request, result, postFix: rotated ? "rotated" : "stable");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContextRequirement_Should_ResolveForEveryType_When_InterfaceFieldReturnsTypesWithOwnLookups(
        bool rotated)
    {
        // arrange
        var orders = new OrderList(rotated);
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b.AddQueryType<Orders.Query>().AddType<Orders.Crate>().AddType<Orders.Bag>(),
                    configureServices: s => s.AddSingleton(orders))),
                ("inventory", CreateSourceSchema(
                    "inventory",
                    b => b.AddQueryType<ContextInventory.Query>().AddType<ContextInventory.IBox>())),
                ("shipping", CreateSourceSchema(
                    "shipping",
                    b => b.AddQueryType<ContextShipping.Query>().AddType<ContextShipping.IBox>()))
            ],
            enableGlobalObjectIdentification: false);

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  piece {
                    id
                    pieceCost
                  }
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, orders.Calls);
        await MatchSnapshotAsync(gateway, request, result, postFix: rotated ? "rotated" : "stable");
    }

    [Fact]
    public async Task ContextRequirement_Should_ResolveForEveryType_When_AProvidedFieldIsSelectedNextToIt()
    {
        // arrange
        var orders = new ChangingOrderList();
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b
                        .AddApolloFederation()
                        .AddQueryType<ProvidingOrders.Query>()
                        .AddType<ProvidingOrders.Crate>()
                        .AddType<ProvidingOrders.Bag>(),
                    configureServices: s => s.AddSingleton(orders))),
                ("inventory", CreateSourceSchema(
                    "inventory",
                    b => b.AddQueryType<ContextInventory.Query>().AddType<ContextInventory.IBox>())),
                ("shipping", CreateSourceSchema(
                    "shipping",
                    b => b.AddQueryType<ContextShipping.Query>().AddType<ContextShipping.IBox>()))
            ],
            enableGlobalObjectIdentification: false);

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  part {
                    size
                  }
                  piece {
                    id
                    pieceCost
                  }
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orders.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContextRequirement_Should_ResolveForEveryType_When_AConditionalTypeFragmentIsSelectedNextToIt(
        bool includeFragment)
    {
        // arrange
        var orders = new ChangingOrderList();
        using var gateway = await CreateTaggedOrdersGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query($a: Boolean!) {
              orders {
                nr
                box {
                  sku
                  ... on Crate @include(if: $a) {
                    tag
                  }
                  piece {
                    id
                    pieceCost
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = includeFragment });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: includeFragment ? "included" : "excluded");
        Assert.Equal(1, orders.Calls);
    }

    [Fact]
    public async Task ContextRequirement_Should_DeferForEveryType_When_ATypeFragmentIsSelectedNextToIt()
    {
        // arrange
        var orders = new ChangingOrderList();
        using var gateway = await CreateTaggedOrdersGatewayAsync(orders);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              ... @defer {
                orders {
                  nr
                  box {
                    sku
                    ... on Crate {
                      tag
                    }
                    piece {
                      id
                      pieceCost
                    }
                  }
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
        Assert.Equal(1, orders.Calls);
    }

    private Task<Gateway> CreateTaggedOrdersGatewayAsync(ChangingOrderList orders)
        => CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b
                        .AddQueryType<TaggedOrders.Query>()
                        .AddType<TaggedOrders.Crate>()
                        .AddType<TaggedOrders.Bag>(),
                    configureServices: s => s.AddSingleton(orders))),
                ("inventory", CreateSourceSchema(
                    "inventory",
                    b => b.AddQueryType<ContextInventory.Query>().AddType<ContextInventory.IBox>())),
                ("shipping", CreateSourceSchema(
                    "shipping",
                    b => b.AddQueryType<ContextShipping.Query>().AddType<ContextShipping.IBox>()))
            ],
            enableGlobalObjectIdentification: false);

    public sealed class OrderList(bool rotated)
    {
        private int _calls;

        public int Calls => _calls;

        public int[] Next()
        {
            Interlocked.Increment(ref _calls);
            return rotated ? [2, 3, 1] : [1, 2, 3];
        }
    }

    public sealed class ChangingOrderList
    {
        private int _calls;

        public int Calls => _calls;

        public int[] Next()
            => (Interlocked.Increment(ref _calls) % 3) switch
            {
                1 => [2, 3, 1],
                2 => [3, 1, 2],
                _ => [1, 2, 3]
            };
    }

    public static class Orders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderList list) => [.. list.Next().Select(n => new Order(n))];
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
        public sealed record Crate(string Sku) : IBox;

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox;
    }

    public static class TaggedOrders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] ChangingOrderList list) => [.. list.Next().Select(n => new Order(n))];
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
            public string Tag => $"C:{Sku}";
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox;
    }

    public static class ProvidingOrders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] ChangingOrderList list) => [.. list.Next().Select(n => new Order(n))];
        }

        public sealed record Order(int Nr)
        {
            [Apollo.Provides("part { size }")]
            public IBox? Box => Nr == 2 ? new Bag { Sku = "b2" } : new Crate { Sku = $"c{Nr}" };
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string Sku { get; }

            Part Part { get; }
        }

        [Apollo.Key("sku")]
        public sealed class Crate : IBox
        {
            public required string Sku { get; init; }

            [Apollo.External]
            public Part Part => new(100 + int.Parse(Sku[1..]));

            [ReferenceResolver]
            public static Crate Resolve(string sku) => new() { Sku = sku };
        }

        [Apollo.Key("sku")]
        public sealed class Bag : IBox
        {
            public required string Sku { get; init; }

            [Apollo.External]
            public Part Part => new(200 + int.Parse(Sku[1..]));

            [ReferenceResolver]
            public static Bag Resolve(string sku) => new() { Sku = sku };
        }

        public sealed record Part([property: Apollo.External] int Size);
    }

    public static class Inventory
    {
        public sealed class Query
        {
            [Lookup, Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup, Internal]
            public Bag? GetBagBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku)
        {
            public int? Weight => 100 + int.Parse(Sku[1..]);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku)
        {
            public int? Weight => 200 + int.Parse(Sku[1..]);
        }
    }

    public static class ContextInventory
    {
        public sealed class Query
        {
            [Lookup, Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup, Internal]
            public Bag? GetBagBySku(string sku) => new(sku);
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            Part Part { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            public Part Part => new(100 + int.Parse(Sku[1..]));
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public Part Part => new(200 + int.Parse(Sku[1..]));
        }

        public sealed record Part(int Size);
    }

    public static class Shipping
    {
        public sealed class Query
        {
            [Lookup, Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup, Internal]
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

            public string? GetBoxCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            string? IBox.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }
    }

    public static class ContextShipping
    {
        public sealed class Query
        {
            [Lookup, Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup, Internal]
            public Bag? GetBagBySku(string sku) => new(sku);

            [Lookup, Internal]
            public Piece? GetPieceById(string id) => new(id);
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            Piece? Piece { get; }
        }

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Crate(string Sku) : IBox
        {
            public Piece? Piece => new($"p{Sku[1..]}");
        }

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Bag(string Sku) : IBox
        {
            public Piece? Piece => new($"p{Sku[1..]}");
        }

        [EntityKey("id")]
        public sealed record Piece(string Id)
        {
            public string? GetPieceCost([Require("$box.part.size")] int size) => $"{Id}:{size}";
        }
    }
}
