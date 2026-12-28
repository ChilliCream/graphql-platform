using HotChocolate.ApolloFederation.Resolvers;
using HotChocolate.ApolloFederation.Types;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class ApolloRequiresInConditionalFragmentTests : FusionTestBase
{
    private const string Query =
        """
        query($x: Boolean!) {
          orders {
            nr
            box {
              boxCost
              ... on Crate @include(if: $x) {
                c: boxCost
              }
            }
          }
        }
        """;

    [Fact]
    public async Task Execute_Should_ResolveCostOfEveryBox_When_IncludedFragmentSelectsRequiringFieldAgain()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            Query,
            variables: new Dictionary<string, object?> { ["x"] = true });

        // act
        // every call returns the orders rotated by one more position
        using var first = await PostAsync(client, request);
        using var second = await PostAsync(client, request);

        // assert
        new object?[] { first, second }.MatchInlineSnapshots(
        [
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "box": {
                      "boxCost": "c1:101",
                      "c": "c1:101"
                    }
                  },
                  {
                    "nr": 2,
                    "box": {
                      "boxCost": "b2:202"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "boxCost": "c3:103",
                      "c": "c3:103"
                    }
                  }
                ]
              }
            }
            """,
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 2,
                    "box": {
                      "boxCost": "b2:202"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "boxCost": "c3:103",
                      "c": "c3:103"
                    }
                  },
                  {
                    "nr": 1,
                    "box": {
                      "boxCost": "c1:101",
                      "c": "c1:101"
                    }
                  }
                ]
              }
            }
            """
        ]);
    }

    [Fact]
    public async Task Execute_Should_ResolveCostOfEveryBox_When_ExcludedFragmentSelectsRequiringFieldAgain()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            Query,
            variables: new Dictionary<string, object?> { ["x"] = false });

        // act
        // every call returns the orders rotated by one more position
        using var first = await PostAsync(client, request);
        using var second = await PostAsync(client, request);

        // assert
        new object?[] { first, second }.MatchInlineSnapshots(
        [
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "box": {
                      "boxCost": "c1:101"
                    }
                  },
                  {
                    "nr": 2,
                    "box": {
                      "boxCost": "b2:202"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "boxCost": "c3:103"
                    }
                  }
                ]
              }
            }
            """,
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 2,
                    "box": {
                      "boxCost": "b2:202"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "boxCost": "c3:103"
                    }
                  },
                  {
                    "nr": 1,
                    "box": {
                      "boxCost": "c1:101"
                    }
                  }
                ]
              }
            }
            """
        ]);
    }

    private async Task<Gateway> CreateGatewayAsync()
    {
        var orders = CreateSourceSchema(
            "orders",
            builder => builder
                .AddQueryType<Orders.Query>()
                .AddType<Orders.Crate>()
                .AddType<Orders.Bag>(),
            configureServices: services => services.AddSingleton<RotatingOrderNumbers>());
        var shipping = CreateSourceSchema(
            "shipping",
            builder => builder
                .AddApolloFederation()
                .AddQueryType<Shipping.Query>(d => d.Name("Query"))
                .AddType<Shipping.IBox>()
                .AddType<Shipping.Crate>()
                .AddType<Shipping.Bag>());

        return await CreateCompositeSchemaAsync(
            [("orders", orders), ("shipping", shipping)],
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false);
    }

    private static async Task<OperationResult> PostAsync(GraphQLHttpClient client, OperationRequest request)
    {
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);
        return await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
    }

    // Returns the order numbers 1 to 3, rotated by one more position on every call.
    public sealed class RotatingOrderNumbers
    {
        private int _calls = -1;

        public IEnumerable<int> Next()
        {
            var shift = Interlocked.Increment(ref _calls) % 3;
            return Enumerable.Range(0, 3).Select(i => ((i + shift) % 3) + 1);
        }
    }

    // orders holds the crates c1 and c3 and the bag b2, and its interface declares the weight.
    public static class Orders
    {
        public sealed class Query
        {
            public IEnumerable<Order> GetOrders([Service] RotatingOrderNumbers numbers)
                => numbers.Next().Select(nr => new Order(nr));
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
            public int? Weight => 100 + int.Parse(Sku[1..]);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public int? Weight => 200 + int.Parse(Sku[1..]);
        }
    }

    // shipping keys each box type and reports in the cost the weight its representation carried.
    public static class Shipping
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
            public string? GetBoxCost() => $"{Sku}:{Weight}";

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
            public string? GetBoxCost() => $"{Sku}:{Weight}";

            [ReferenceResolver]
            public static Bag ResolveReference(string sku) => new() { Sku = sku };
        }
    }
}
