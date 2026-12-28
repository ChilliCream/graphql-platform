using HotChocolate.ApolloFederation.Resolvers;
using HotChocolate.ApolloFederation.Types;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ShareableAttribute = HotChocolate.Types.Composite.ShareableAttribute;

namespace HotChocolate.Fusion;

// The shipping source schema serves the boxes through one lookup that returns the interface, and
// boxCost requires the weight, which only orders owns. Each test runs with the root list in its
// stable and in a rotated order.
public sealed class ImplementingTypeRequirementTests : FusionTestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ReturnFieldsOfEveryType_When_FragmentSelectsFieldWithRequirement(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        using var gateway = await CreateGatewayAsync(sequence, withTub: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  label
                  ... on Crate {
                    crateOnly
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
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ReturnFieldsOfEveryType_When_EachTypeHasFragment(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        using var gateway = await CreateGatewayAsync(sequence, withTub: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  label
                  ... on Crate {
                    crateOnly
                    c: boxCost
                  }
                  ... on Bag {
                    bagOnly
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
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ReturnFieldsOfEveryType_When_ThreeTypesImplementTheInterface(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 4);
        using var gateway = await CreateGatewayAsync(sequence, withTub: true);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  label
                  ... on Crate {
                    crateOnly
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
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ReturnFieldsOfEveryType_When_FragmentHasIncludeCondition(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        using var gateway = await CreateGatewayAsync(sequence, withTub: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query($include: Boolean!) {
              orders {
                nr
                box {
                  sku
                  label
                  ... on Crate @include(if: $include) {
                    crateOnly
                    boxCost
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["include"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ComputeFieldWithRequiredValue_When_SelectedOnInterface(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        using var gateway = await CreateGatewayAsync(sequence, withTub: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  label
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
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ComputeFieldWithRequiredValue_When_FragmentSelectsOtherField(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        using var gateway = await CreateGatewayAsync(sequence, withTub: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  label
                  boxCost
                  ... on Crate {
                    crateOnly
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
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ComputeFieldWithRequiredValue_When_FragmentSelectsFieldAgain(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        using var gateway = await CreateGatewayAsync(sequence, withTub: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  label
                  boxCost
                  ... on Crate {
                    crateOnly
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
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ComputeFieldWithRequiredValue_When_FieldIsSelectedAlone(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        using var gateway = await CreateGatewayAsync(sequence, withTub: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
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
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ComputeFieldWithRequiredValue_When_RequiringSchemaServesRootField(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        var orders = CreateSourceSchema(
            "orders",
            b => b
                .AddQueryType<WeightOrders.Query>()
                .AddType<WeightOrders.Crate>()
                .AddType<WeightOrders.Bag>());
        var shipping = CreateSourceSchema(
            "shipping",
            b => b
                .AddQueryType<RootShipping.Query>()
                .AddType<RootShipping.Box>()
                .AddType<RootShipping.Crate>()
                .AddType<RootShipping.Bag>(),
            configureServices: services => services.AddSingleton(sequence));
        using var gateway = await CreateGatewayAsync([("orders", orders), ("shipping", shipping)]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              boxes {
                sku
                boxCost
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Interface_Should_ComputeFieldWithRequiredValue_When_RequiredValueComesFromThirdSchema(
        bool withTub,
        bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, withTub ? 4 : 3);
        var orders = CreateSourceSchema(
            "orders",
            b =>
            {
                b.AddQueryType<Orders.Query>().AddType<Orders.Crate>().AddType<Orders.Bag>();

                if (withTub)
                {
                    b.AddType<Orders.Tub>();
                }
            },
            configureServices: services => services.AddSingleton(sequence));
        var shipping = CreateSourceSchema(
            "shipping",
            b =>
            {
                b.AddQueryType<PartShipping.Query>()
                    .AddType<PartShipping.Box>()
                    .AddType<PartShipping.Crate>()
                    .AddType<PartShipping.Bag>();

                if (withTub)
                {
                    b.AddType<PartShipping.Tub>();
                }
            });
        var inventory = CreateSourceSchema(
            "inventory",
            b =>
            {
                b.AddQueryType<PartInventory.Query>()
                    .AddType<PartInventory.Box>()
                    .AddType<PartInventory.Crate>()
                    .AddType<PartInventory.Bag>();

                if (withTub)
                {
                    b.AddTypeExtension<PartInventory.TubQuery>().AddType<PartInventory.Tub>();
                }
            });
        using var gateway = await CreateGatewayAsync(
            [("orders", orders), ("shipping", shipping), ("inventory", inventory)]);

        // act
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

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(
            gateway,
            request,
            result,
            postFix: (withTub ? "ThreeTypes_" : "TwoTypes_") + Order(rotate));
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Interface_Should_ComputeFieldWithRequiredValue_When_FieldReadsRequiredValueThroughContext(
        bool withTub,
        bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, withTub ? 4 : 3);
        var orders = CreateSourceSchema(
            "orders",
            b =>
            {
                b.AddQueryType<Orders.Query>()
                    .AddTypeExtension<BoxLookupOrders.Query>()
                    .AddType<Orders.Crate>()
                    .AddType<Orders.Bag>();

                if (withTub)
                {
                    b.AddTypeExtension<BoxLookupOrders.TubQuery>().AddType<Orders.Tub>();
                }
            },
            configureServices: services => services.AddSingleton(sequence));
        var shipping = CreateSourceSchema(
            "shipping",
            b =>
            {
                b.AddQueryType<FeaturedShipping.Query>()
                    .AddType<FeaturedShipping.Box>()
                    .AddType<FeaturedShipping.Crate>()
                    .AddType<FeaturedShipping.Bag>();

                if (withTub)
                {
                    b.AddTypeExtension<FeaturedShipping.TubQuery>().AddType<FeaturedShipping.Tub>();
                }
            });
        var inventory = CreateSourceSchema(
            "inventory",
            b =>
            {
                b.AddQueryType<PartInventory.Query>()
                    .AddType<PartInventory.Box>()
                    .AddType<PartInventory.Crate>()
                    .AddType<PartInventory.Bag>();

                if (withTub)
                {
                    b.AddTypeExtension<PartInventory.TubQuery>().AddType<PartInventory.Tub>();
                }
            });
        using var gateway = await CreateGatewayAsync(
            [("orders", orders), ("shipping", shipping), ("inventory", inventory)]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  boxCost
                  piece {
                    id
                    pieceCost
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
        await MatchSnapshotAsync(
            gateway,
            request,
            result,
            postFix: (withTub ? "ThreeTypes_" : "TwoTypes_") + Order(rotate));
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ComputeFieldWithRequiredValue_When_RootFragmentIsDeferred(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        using var gateway = await CreateGatewayAsync(sequence, withTub: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              ... @defer {
                orders {
                  nr
                  box {
                    sku
                    label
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
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate), stableStream: true);
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ComputeFieldWithRequiredValue_When_DeferredFragmentSelectsFieldAgain(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        using var gateway = await CreateGatewayAsync(sequence, withTub: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              ... @defer {
                orders {
                  nr
                  box {
                    sku
                    label
                    boxCost
                    ... on Crate {
                      crateOnly
                      boxCost
                    }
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
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate), stableStream: true);
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ComputeFieldWithRequiredValue_When_ApolloSchemaHasKeyOnInterface(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        using var gateway = await CreateApolloGatewayAsync(sequence, SourceSchemaClientCapabilities.Default);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  label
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
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ComputeFieldWithRequiredValue_When_ApolloSchemaGetsBagWithoutWeight(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        var orders = CreateSourceSchema(
            "orders",
            b => b
                .AddQueryType<BagWithoutWeightOrders.Query>()
                .AddType<Orders.Crate>()
                .AddType<BagWithoutWeightOrders.Bag>(),
            configureServices: services => services.AddSingleton(sequence));
        using var gateway = await CreateApolloGatewayAsync(orders, SourceSchemaClientCapabilities.Default);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  label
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
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ComputeFieldWithRequiredValue_When_ApolloSchemaIsNotBatched(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        using var gateway = await CreateApolloGatewayAsync(sequence, SourceSchemaClientCapabilities.None);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  label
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
        await MatchSnapshotAsync(gateway, request, result, postFix: Order(rotate));
        Assert.Equal(1, sequence.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interface_Should_ComputeFieldWithRequiredValue_When_ApolloSchemaGetsFragmentPerType(bool rotate)
    {
        // arrange
        var sequence = new OrderSequence(rotate, 3);
        using var gateway = await CreateApolloGatewayAsync(sequence, SourceSchemaClientCapabilities.Default);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  label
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
        Assert.Equal(1, sequence.Calls);
    }

    private Task<Gateway> CreateApolloGatewayAsync(
        OrderSequence sequence,
        SourceSchemaClientCapabilities capabilities)
        => CreateApolloGatewayAsync(
            CreateSourceSchema(
                "orders",
                b => b.AddQueryType<Orders.Query>().AddType<Orders.Crate>().AddType<Orders.Bag>(),
                configureServices: services => services.AddSingleton(sequence)),
            capabilities);

    private async Task<Gateway> CreateApolloGatewayAsync(
        TestServer orders,
        SourceSchemaClientCapabilities capabilities)
    {
        var shipping = CreateSourceSchema(
            "shipping",
            b => b
                .AddApolloFederation()
                .AddQueryType<ApolloShipping.Query>(d => d.Name("Query"))
                .AddType<ApolloShipping.IBox>()
                .AddType<ApolloShipping.Crate>()
                .AddType<ApolloShipping.Bag>(),
            capabilities: capabilities);

        return await CreateGatewayAsync([("orders", orders), ("shipping", shipping)]);
    }

    private async Task<Gateway> CreateGatewayAsync(OrderSequence sequence, bool withTub)
    {
        var orders = CreateSourceSchema(
            "orders",
            b =>
            {
                b.AddQueryType<Orders.Query>().AddType<Orders.Crate>().AddType<Orders.Bag>();

                if (withTub)
                {
                    b.AddType<Orders.Tub>();
                }
            },
            configureServices: services => services.AddSingleton(sequence));
        var shipping = CreateSourceSchema(
            "shipping",
            b =>
            {
                b.AddQueryType<InterfaceLookupShipping.Query>()
                    .AddType<InterfaceLookupShipping.Box>()
                    .AddType<InterfaceLookupShipping.Crate>()
                    .AddType<InterfaceLookupShipping.Bag>();

                if (withTub)
                {
                    b.AddType<InterfaceLookupShipping.Tub>();
                }
            });

        return await CreateGatewayAsync([("orders", orders), ("shipping", shipping)]);
    }

    private Task<Gateway> CreateGatewayAsync((string SchemaName, TestServer Server)[] sourceSchemas)
        => CreateCompositeSchemaAsync(sourceSchemas, enableGlobalObjectIdentification: false);

    private static string Order(bool rotate) => rotate ? "Rotated" : "Stable";

    private static int Number(string sku) => int.Parse(sku[1..]);

    private static string Cost(string sku, int? weight) => $"{sku}:{weight}";

    // Returns the order numbers 1 to count, on every call shifted by one more place when rotating.
    public sealed class OrderSequence(bool rotate, int count)
    {
        private int _calls;

        public int Calls => _calls;

        public int[] Next()
        {
            var call = Interlocked.Increment(ref _calls);
            var shift = rotate ? call % count : 0;
            var numbers = Enumerable.Range(1, count).ToArray();
            return [.. numbers.Skip(shift), .. numbers.Take(shift)];
        }
    }

    // The order 2 holds the bag b2, the order 4 the tub t4 and every other order a crate. The weight
    // of a box is its number plus 100 for a crate, 200 for a bag and 300 for a tub.
    public static class Orders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderSequence sequence)
                => [.. sequence.Next().Select(nr => new Order(nr))];
        }

        public sealed record Order(int Nr)
        {
            public IBox Box
                => Nr switch
                {
                    2 => new Bag("b2"),
                    4 => new Tub("t4"),
                    _ => new Crate($"c{Nr}")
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
            public int? Weight => 100 + Number(Sku);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public int? Weight => 200 + Number(Sku);
        }

        [EntityKey("sku")]
        public sealed record Tub(string Sku) : IBox
        {
            public int? Weight => 300 + Number(Sku);
        }
    }

    // As Orders with two types, and the bag b2 has no weight.
    public static class BagWithoutWeightOrders
    {
        public sealed class Query
        {
            public Order[] GetOrders([Service] OrderSequence sequence)
                => [.. sequence.Next().Select(nr => new Order(nr))];
        }

        public sealed record Order(int Nr)
        {
            public Orders.IBox Box => Nr == 2 ? new Bag("b2") : new Orders.Crate($"c{Nr}");
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : Orders.IBox
        {
            public int? Weight => null;
        }
    }

    // Orders serves the weight of crates and bags through one lookup per type and has no root list.
    public static class WeightOrders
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
            public int? Weight => 100 + Number(Sku);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku)
        {
            public int? Weight => 200 + Number(Sku);
        }
    }

    // One lookup returns the interface for every box, and each type requires the weight for boxCost.
    public static class InterfaceLookupShipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Box? GetBoxBySku(string sku)
                => sku[0] switch
                {
                    'b' => new Bag(sku),
                    't' => new Tub(sku),
                    _ => new Crate(sku)
                };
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
            public string? Label => "label " + Sku;

            public string? CrateOnly => "crate " + Sku;

            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => Cost(Sku, weight);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : Box
        {
            public string? Label => "label " + Sku;

            public string? BagOnly => "bag " + Sku;

            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => Cost(Sku, weight);
        }

        [EntityKey("sku")]
        public sealed record Tub(string Sku) : Box
        {
            public string? Label => "label " + Sku;

            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => Cost(Sku, weight);
        }
    }

    // Shipping serves the root list of boxes itself, the crates c1 and c3 and the bag b2 at place 2.
    public static class RootShipping
    {
        public sealed class Query
        {
            public Box[] GetBoxes([Service] OrderSequence sequence)
                => [.. sequence.Next().Select(nr => nr == 2 ? (Box)new Bag("b2") : new Crate($"c{nr}"))];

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
            string Sku { get; }

            string? BoxCost { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : Box
        {
            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => Cost(Sku, weight);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : Box
        {
            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("weight")] int? weight) => Cost(Sku, weight);
        }
    }

    // One lookup returns the interface for every box, and each type requires the size of its part.
    public static class PartShipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Box? GetBoxBySku(string sku)
                => sku[0] switch
                {
                    'b' => new Bag(sku),
                    't' => new Tub(sku),
                    _ => new Crate(sku)
                };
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

            public string? GetBoxCost([Require("part.size")] int? size) => Cost(Sku, size);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : Box
        {
            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("part.size")] int? size) => Cost(Sku, size);
        }

        [EntityKey("sku")]
        public sealed record Tub(string Sku) : Box
        {
            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("part.size")] int? size) => Cost(Sku, size);
        }
    }

    // The inventory owns the part of each box through one lookup per type. The size of a part is the
    // number of its box plus 100 for a crate, 200 for a bag and 300 for a tub.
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

        [ExtendObjectType(OperationTypeNames.Query)]
        public sealed class TubQuery
        {
            [Lookup]
            [Internal]
            public Tub? GetTubBySku(string sku) => new(sku);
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

        [EntityKey("sku")]
        public sealed record Tub(string Sku) : Box
        {
            [Shareable]
            public Part Part => new(300 + Number(Sku));
        }

        public sealed record Part([property: Shareable] int Size);
    }

    // Orders also resolves each box type by its sku, for the boxes of the featured list of shipping.
    public static class BoxLookupOrders
    {
        [ExtendObjectType(OperationTypeNames.Query)]
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Orders.Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Orders.Bag? GetBagBySku(string sku) => new(sku);
        }

        [ExtendObjectType(OperationTypeNames.Query)]
        public sealed class TubQuery
        {
            [Lookup]
            [Internal]
            public Orders.Tub? GetTubBySku(string sku) => new(sku);
        }
    }

    // Shipping serves the boxes through one lookup per type and returns them as the interface from
    // featured. boxCost requires the size of the part, and the piece of a box reads it through a context.
    public static class FeaturedShipping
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
            public Piece? GetPieceById(string id) => new(id);

            public Box[] GetFeatured() => [new Crate("c9")];
        }

        [ExtendObjectType(OperationTypeNames.Query)]
        public sealed class TubQuery
        {
            [Lookup]
            [Internal]
            public Tub? GetTubBySku(string sku) => new(sku);
        }

        [InterfaceType("Box")]
        public interface Box
        {
            Piece? Piece { get; }

            string? BoxCost { get; }
        }

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Crate(string Sku) : Box
        {
            public Piece? Piece => new($"p{Number(Sku)}");

            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("part.size")] int? size) => Cost(Sku, size);
        }

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Bag(string Sku) : Box
        {
            public Piece? Piece => new($"p{Number(Sku)}");

            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("part.size")] int? size) => Cost(Sku, size);
        }

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Tub(string Sku) : Box
        {
            public Piece? Piece => new($"p{Number(Sku)}");

            string? Box.BoxCost => null;

            public string? GetBoxCost([Require("part.size")] int? size) => Cost(Sku, size);
        }

        [EntityKey("id")]
        public sealed record Piece(string Id)
        {
            public string? GetPieceCost([Require("$box.part.size")] int size) => Cost(Id, size);
        }
    }

    // An Apollo Federation shipping with the key on the interface and on each type, and the weight
    // required on each type.
    public static class ApolloShipping
    {
        public sealed class Query;

        [InterfaceType("Box")]
        [Key("sku")]
        public interface IBox
        {
            string Sku { get; }

            string? Label { get; }

            string? BoxCost { get; }

            // The representation names the interface, so the weight is read from it directly.
            [ReferenceResolver]
            static IBox ResolveReference(string sku, IResolverContext context)
            {
                var representation = context.GetLocalStateOrDefault<ObjectValueNode>("data");
                var weight = representation?.Fields.FirstOrDefault(f => f.Name.Value == "weight")?.Value
                    is IntValueNode value
                        ? value.ToInt32()
                        : (int?)null;

                return sku[0] == 'b'
                    ? new Bag { Sku = sku, Weight = weight }
                    : new Crate { Sku = sku, Weight = weight };
            }
        }

        [GraphQLName("Crate")]
        [Key("sku")]
        public sealed class Crate : IBox
        {
            public required string Sku { get; init; }

            [External]
            public int? Weight { get; set; }

            public string? Label => "label " + Sku;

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

            public string? Label => "label " + Sku;

            string? IBox.BoxCost => null;

            [Requires("weight")]
            public string? GetBoxCost() => Cost(Sku, Weight);

            [ReferenceResolver]
            public static Bag ResolveReference(string sku) => new() { Sku = sku };
        }
    }
}
