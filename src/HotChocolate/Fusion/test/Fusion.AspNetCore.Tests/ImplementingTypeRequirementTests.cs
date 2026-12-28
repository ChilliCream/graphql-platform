using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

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
}
