using HotChocolate.Execution.Configuration;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

// The shipping source schema serves boxCost with a requirement on the weight, which only orders
// owns. When the only field of a fragment on an implementing type is such a field, the lookup
// of shipping returns the abstract type and still has to be asked for the implementing type.
// The lookup step of a field whose requirement a third source schema serves is covered too.
// Each test runs with the root list in its stable and in a rotated order.
public sealed class LookupTypeRefinementRequirementTests : FusionTestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lookup_Should_ResolveRequirement_When_FragmentSelectsOnlyFieldWithRequirement(bool rotate)
    {
        // arrange
        using var orders = CreateOrders(
            b => b
                .AddQueryType<SingleBoxOrders.Query>()
                .AddType<SingleBoxOrders.Crate>()
                .AddType<SingleBoxOrders.Bag>(),
            rotate);
        using var shipping = CreateShipping(
            b => b
                .AddQueryType<InterfaceLookupShipping.Query>()
                .AddType<InterfaceLookupShipping.Box>()
                .AddType<InterfaceLookupShipping.Crate>()
                .AddType<InterfaceLookupShipping.Bag>());

        using var gateway = await CreateCompositeSchemaAsync([("orders", orders), ("shipping", shipping)]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery {
              orders {
                nr
                box {
                  ... on Crate {
                    boxCost
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lookup_Should_ResolveRequirement_When_EachImplementingTypeHasFragment(bool rotate)
    {
        // arrange
        using var orders = CreateOrders(
            b => b
                .AddQueryType<SingleBoxOrders.Query>()
                .AddType<SingleBoxOrders.Crate>()
                .AddType<SingleBoxOrders.Bag>(),
            rotate);
        using var shipping = CreateShipping(
            b => b
                .AddQueryType<InterfaceLookupShipping.Query>()
                .AddType<InterfaceLookupShipping.Box>()
                .AddType<InterfaceLookupShipping.Crate>()
                .AddType<InterfaceLookupShipping.Bag>());

        using var gateway = await CreateCompositeSchemaAsync([("orders", orders), ("shipping", shipping)]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery {
              orders {
                nr
                box {
                  ... on Crate {
                    boxCost
                  }
                  ... on Bag {
                    boxCost
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lookup_Should_ResolveRequirement_When_FieldIsAliased(bool rotate)
    {
        // arrange
        using var orders = CreateOrders(
            b => b
                .AddQueryType<SingleBoxOrders.Query>()
                .AddType<SingleBoxOrders.Crate>()
                .AddType<SingleBoxOrders.Bag>(),
            rotate);
        using var shipping = CreateShipping(
            b => b
                .AddQueryType<InterfaceLookupShipping.Query>()
                .AddType<InterfaceLookupShipping.Box>()
                .AddType<InterfaceLookupShipping.Crate>()
                .AddType<InterfaceLookupShipping.Bag>());

        using var gateway = await CreateCompositeSchemaAsync([("orders", orders), ("shipping", shipping)]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery {
              orders {
                nr
                box {
                  ... on Crate {
                    crateCost: boxCost
                  }
                  ... on Bag {
                    bagCost: boxCost
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Lookup_Should_ResolveRequirement_When_FieldHasIncludeCondition(bool include, bool rotate)
    {
        // arrange
        using var orders = CreateOrders(
            b => b
                .AddQueryType<SingleBoxOrders.Query>()
                .AddType<SingleBoxOrders.Crate>()
                .AddType<SingleBoxOrders.Bag>(),
            rotate);
        using var shipping = CreateShipping(
            b => b
                .AddQueryType<InterfaceLookupShipping.Query>()
                .AddType<InterfaceLookupShipping.Box>()
                .AddType<InterfaceLookupShipping.Crate>()
                .AddType<InterfaceLookupShipping.Bag>());

        using var gateway = await CreateCompositeSchemaAsync([("orders", orders), ("shipping", shipping)]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery($include: Boolean!) {
              orders {
                nr
                box {
                  ... on Crate {
                    boxCost @include(if: $include)
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["include"] = include });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: $"{include}_{Order(rotate)}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lookup_Should_ResolveRequirement_When_InterfaceFieldDeclaresRequirement(bool rotate)
    {
        // arrange
        using var orders = CreateOrders(
            b => b
                .AddQueryType<InterfaceWeightOrders.Query>()
                .AddType<InterfaceWeightOrders.Crate>()
                .AddType<InterfaceWeightOrders.Bag>(),
            rotate);
        using var shipping = CreateShipping(
            b => b
                .AddQueryType<InterfaceRequirementShipping.Query>()
                .AddType<InterfaceRequirementShipping.Box>()
                .AddType<InterfaceRequirementShipping.Crate>()
                .AddType<InterfaceRequirementShipping.Bag>());

        using var gateway = await CreateCompositeSchemaAsync([("orders", orders), ("shipping", shipping)]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery {
              orders {
                nr
                box {
                  ... on Crate {
                    boxCost
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lookup_Should_ResolveRequirement_When_LookupReturnsUnion(bool rotate)
    {
        // arrange
        using var orders = CreateOrders(
            b => b
                .AddQueryType<UnionOrders.Query>()
                .AddType<UnionOrders.Crate>()
                .AddType<UnionOrders.Bag>(),
            rotate);
        using var shipping = CreateShipping(
            b => b
                .AddQueryType<UnionLookupShipping.Query>()
                .AddType<UnionLookupShipping.Box>()
                .AddType<UnionLookupShipping.Crate>()
                .AddType<UnionLookupShipping.Bag>());

        using var gateway = await CreateCompositeSchemaAsync([("orders", orders), ("shipping", shipping)]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery {
              orders {
                nr
                box {
                  ... on Crate {
                    boxCost
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lookup_Should_ResolveRequirement_When_LookupReturnsInterfaceObject(bool rotate)
    {
        // arrange
        using var orders = CreateOrders(
            b => b
                .AddQueryType<KeyedBoxOrders.Query>()
                .AddType<KeyedBoxOrders.Crate>()
                .AddType<KeyedBoxOrders.Bag>(),
            rotate);
        using var shipping = CreateSourceSchema(
            "shipping",
            """
            type Query {
              boxBySku(sku: String!): Box @lookup @internal
            }

            type Box @interfaceObject @key(fields: "sku") {
              sku: String!
              boxCost(weight: Int @require(field: "weight")): String
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync([("orders", orders), ("shipping", shipping)]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery {
              orders {
                nr
                box {
                  ... on Crate {
                    boxCost
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lookup_Should_ResolveRequirement_When_FragmentIsOnListItem(bool rotate)
    {
        // arrange
        using var orders = CreateOrders(
            b => b
                .AddQueryType<BoxListOrders.Query>()
                .AddType<BoxListOrders.Crate>()
                .AddType<BoxListOrders.Bag>(),
            rotate);
        using var shipping = CreateShipping(
            b => b
                .AddQueryType<InterfaceLookupShipping.Query>()
                .AddType<InterfaceLookupShipping.Box>()
                .AddType<InterfaceLookupShipping.Crate>()
                .AddType<InterfaceLookupShipping.Bag>());

        using var gateway = await CreateCompositeSchemaAsync([("orders", orders), ("shipping", shipping)]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery {
              orders {
                nr
                boxes {
                  ... on Crate {
                    boxCost
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
    }

    [Fact]
    public async Task Lookup_Should_ResolveRequirement_When_FieldIsSelectedBelowMutation()
    {
        // arrange
        using var orders = CreateOrders(
            b => b
                .AddQueryType<SingleBoxOrders.Query>()
                .AddMutationType<SingleBoxOrders.Mutation>()
                .AddType<SingleBoxOrders.Crate>()
                .AddType<SingleBoxOrders.Bag>(),
            rotate: false);
        using var shipping = CreateShipping(
            b => b
                .AddQueryType<InterfaceLookupShipping.Query>()
                .AddType<InterfaceLookupShipping.Box>()
                .AddType<InterfaceLookupShipping.Crate>()
                .AddType<InterfaceLookupShipping.Bag>());

        using var gateway = await CreateCompositeSchemaAsync([("orders", orders), ("shipping", shipping)]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            mutation testMutation {
              addBox {
                ... on Crate {
                  boxCost
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lookup_Should_ResolveRequirement_When_RequiredValueComesFromThirdSchemaAndEachTypeHasFragment(
        bool rotate)
    {
        // arrange
        using var orders = CreateOrders(
            b => b
                .AddQueryType<SingleBoxOrders.Query>()
                .AddType<SingleBoxOrders.Crate>()
                .AddType<SingleBoxOrders.Bag>(),
            rotate);
        using var shipping = CreateShipping(
            b => b
                .AddQueryType<ThirdSchemaShipping.Query>()
                .AddType<ThirdSchemaShipping.Box>()
                .AddType<ThirdSchemaShipping.Crate>()
                .AddType<ThirdSchemaShipping.Bag>());
        using var inventory = CreateSourceSchema(
            "inventory",
            b => b
                .AddQueryType<PartInventory.Query>()
                .AddType<PartInventory.Box>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("orders", orders),
            ("shipping", shipping),
            ("inventory", inventory)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery {
              orders {
                nr
                box {
                  sku
                  ... on Crate {
                    boxCost
                  }
                  ... on Bag {
                    boxCost
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lookup_Should_ResolveRequirement_When_RequiredValueComesFromThirdSchemaAndOneTypeHasFragment(
        bool rotate)
    {
        // arrange
        using var orders = CreateOrders(
            b => b
                .AddQueryType<SingleBoxOrders.Query>()
                .AddType<SingleBoxOrders.Crate>()
                .AddType<SingleBoxOrders.Bag>(),
            rotate);
        using var shipping = CreateShipping(
            b => b
                .AddQueryType<ThirdSchemaShipping.Query>()
                .AddType<ThirdSchemaShipping.Box>()
                .AddType<ThirdSchemaShipping.Crate>()
                .AddType<ThirdSchemaShipping.Bag>());
        using var inventory = CreateSourceSchema(
            "inventory",
            b => b
                .AddQueryType<PartInventory.Query>()
                .AddType<PartInventory.Box>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("orders", orders),
            ("shipping", shipping),
            ("inventory", inventory)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery {
              orders {
                nr
                box {
                  sku
                  ... on Crate {
                    boxCost
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
    }

    private TestServer CreateOrders(Action<IRequestExecutorBuilder> configure, bool rotate)
        => CreateSourceSchema(
            "orders",
            configure,
            configureServices: services => services.AddSingleton(new OrderSequence(rotate)));

    private TestServer CreateShipping(Action<IRequestExecutorBuilder> configure)
        => CreateSourceSchema("shipping", configure);

    private static string Order(bool rotate) => rotate ? "Rotated" : "Stable";

    // The first call returns the items in their stable order, or shifted by one when rotating.
    public sealed class OrderSequence(bool rotate)
    {
        private int _calls;

        public T[] Next<T>(T[] items)
        {
            var call = Interlocked.Increment(ref _calls);
            var shift = rotate ? call % items.Length : 0;
            return [.. items.Skip(shift), .. items.Take(shift)];
        }
    }

    private static int Number(string sku) => int.Parse(sku[1..]);

    // The orders 1 and 3 hold the crates c1 and c3, the order 2 holds the bag b2.
    public static class SingleBoxOrders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderSequence sequence)
                => sequence.Next([new Order(1), new Order(2), new Order(3)]);
        }

        public sealed class Mutation
        {
            public IBox AddBox() => new Crate("c1");
        }

        public sealed record Order(int Nr)
        {
            public IBox Box => Nr == 2 ? new Bag("b2") : new Crate($"c{Nr}");
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            public int? Weight => 100 + Number(Sku);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public int? Weight => 200 + Number(Sku);
        }
    }

    // As SingleBoxOrders, and the interface declares the key and the weight the stand-in uses.
    public static class KeyedBoxOrders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderSequence sequence)
                => sequence.Next([new Order(1), new Order(2), new Order(3)]);
        }

        public sealed record Order(int Nr)
        {
            public IBox Box => Nr == 2 ? new Bag("b2") : new Crate($"c{Nr}");
        }

        [InterfaceType("Box")]
        [EntityKey("sku")]
        public interface IBox
        {
            string Sku { get; }

            int? Weight { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            public int? Weight => 100 + Number(Sku);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public int? Weight => 200 + Number(Sku);
        }
    }

    // As SingleBoxOrders, and the interface declares the weight.
    public static class InterfaceWeightOrders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderSequence sequence)
                => sequence.Next([new Order(1), new Order(2), new Order(3)]);
        }

        public sealed record Order(int Nr)
        {
            public IBox Box => Nr == 2 ? new Bag("b2") : new Crate($"c{Nr}");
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
            public int? Weight => 100 + Number(Sku);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public int? Weight => 200 + Number(Sku);
        }
    }

    // As SingleBoxOrders, the order holds the crate and the bag in a list.
    public static class BoxListOrders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderSequence sequence)
                => sequence.Next([new Order(1), new Order(2), new Order(3)]);
        }

        public sealed record Order(int Nr)
        {
            public IBox[] Boxes => [new Crate($"c{2 * Nr - 1}"), new Bag($"b{2 * Nr}")];
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            public int? Weight => 100 + Number(Sku);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public int? Weight => 200 + Number(Sku);
        }
    }

    // As SingleBoxOrders, the box is a union.
    public static class UnionOrders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderSequence sequence)
                => sequence.Next([new Order(1), new Order(2), new Order(3)]);
        }

        public sealed record Order(int Nr)
        {
            public IBox Box => Nr == 2 ? new Bag("b2") : new Crate($"c{Nr}");
        }

        [UnionType("Box")]
        public interface IBox;

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            public int? Weight => 100 + Number(Sku);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public int? Weight => 200 + Number(Sku);
        }
    }

    // One lookup returns the interface, and boxCost needs the weight of the implementing type.
    public static class InterfaceLookupShipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Box? GetBoxBySku(string sku)
                => sku.StartsWith('b') ? new Bag(sku) : new Crate(sku);
        }

        [InterfaceType("Box")]
        public interface Box
        {
            string? Label { get; }

            string? BoxCost { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : Box
        {
            public string? Label => $"label {Sku}";

            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : Box
        {
            public string? Label => $"label {Sku}";

            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }
    }

    // As InterfaceLookupShipping, and the interface field declares the requirement too.
    public static class InterfaceRequirementShipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Box? GetBoxBySku(string sku)
                => sku.StartsWith('b') ? new Bag(sku) : new Crate(sku);
        }

        [InterfaceType("Box")]
        public interface Box
        {
            string? Label { get; }

            string? GetBoxCost([Require("weight")] int? weight);
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : Box
        {
            public string? Label => $"label {Sku}";

            public string? GetBoxCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : Box
        {
            public string? Label => $"label {Sku}";

            public string? GetBoxCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }
    }

    // One lookup returns the union.
    public static class UnionLookupShipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Box? GetBoxBySku(string sku)
                => sku.StartsWith('b') ? new Bag(sku) : new Crate(sku);
        }

        [UnionType("Box")]
        public interface Box;

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : Box
        {
            public string? Label => $"label {Sku}";

            public string? GetBoxCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : Box
        {
            public string? Label => $"label {Sku}";

            public string? GetBoxCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }
    }

    // One lookup returns the interface, and boxCost needs a value that only the inventory owns.
    public static class ThirdSchemaShipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Box? GetBoxBySku(string sku)
                => sku.StartsWith('b') ? new Bag(sku) : new Crate(sku);
        }

        [InterfaceType("Box")]
        public interface Box
        {
            string? BoxCost { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : Box
        {
            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("part.size")] int? size) => $"{Sku}:{size}";
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : Box
        {
            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("part.size")] int? size) => $"{Sku}:{size}";
        }
    }

    // The inventory owns the part of each box, with the size 100 plus the number of a crate
    // and 200 plus the number of a bag.
    public static class PartInventory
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
        public interface Box
        {
            Part Part { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : Box
        {
            [Shareable]
            public Part Part => new(100 + Number(Sku));
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : Box
        {
            [Shareable]
            public Part Part => new(200 + Number(Sku));
        }

        public sealed record Part([property: Shareable] int Size);
    }
}
