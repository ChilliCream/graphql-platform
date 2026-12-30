using HotChocolate.ApolloFederation.Resolvers;
using HotChocolate.ApolloFederation.Types;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class ApolloInterfaceKeyRequiresTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_ResolveLabelOfEveryBox_When_CrateFragmentSelectsRequiringField()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr box { sku label ... on Crate { crateOnly boxCost } } } }");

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
                      "sku": "c1",
                      "label": "label c1",
                      "crateOnly": "crate c1",
                      "boxCost": "c1:101"
                    }
                  },
                  {
                    "nr": 2,
                    "box": {
                      "sku": "b2",
                      "label": "label b2"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "sku": "c3",
                      "label": "label c3",
                      "crateOnly": "crate c3",
                      "boxCost": "c3:103"
                    }
                  },
                  {
                    "nr": 4,
                    "box": {
                      "sku": "t4",
                      "label": "label t4"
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
                      "sku": "b2",
                      "label": "label b2"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "sku": "c3",
                      "label": "label c3",
                      "crateOnly": "crate c3",
                      "boxCost": "c3:103"
                    }
                  },
                  {
                    "nr": 4,
                    "box": {
                      "sku": "t4",
                      "label": "label t4"
                    }
                  },
                  {
                    "nr": 1,
                    "box": {
                      "sku": "c1",
                      "label": "label c1",
                      "crateOnly": "crate c1",
                      "boxCost": "c1:101"
                    }
                  }
                ]
              }
            }
            """
        ]);
    }

    [Fact]
    public async Task Execute_Should_ResolveLabelOfEveryBox_When_BagFragmentSelectsPlainField()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr box { sku label ... on Crate { crateOnly c: boxCost } ... on Bag { bagOnly } } } }");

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
                      "sku": "c1",
                      "label": "label c1",
                      "crateOnly": "crate c1",
                      "c": "c1:101"
                    }
                  },
                  {
                    "nr": 2,
                    "box": {
                      "sku": "b2",
                      "label": "label b2",
                      "bagOnly": "bag b2"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "sku": "c3",
                      "label": "label c3",
                      "crateOnly": "crate c3",
                      "c": "c3:103"
                    }
                  },
                  {
                    "nr": 4,
                    "box": {
                      "sku": "t4",
                      "label": "label t4"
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
                      "sku": "b2",
                      "label": "label b2",
                      "bagOnly": "bag b2"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "sku": "c3",
                      "label": "label c3",
                      "crateOnly": "crate c3",
                      "c": "c3:103"
                    }
                  },
                  {
                    "nr": 4,
                    "box": {
                      "sku": "t4",
                      "label": "label t4"
                    }
                  },
                  {
                    "nr": 1,
                    "box": {
                      "sku": "c1",
                      "label": "label c1",
                      "crateOnly": "crate c1",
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
    public async Task Execute_Should_ResolveRequiringFieldOfBothTypes_When_CrateRequirementSelectsCrate()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr box { sku label ... on Crate { typedCost } ... on Bag { typedCost } } } }");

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
                      "sku": "c1",
                      "label": "label c1",
                      "typedCost": "c1:101"
                    }
                  },
                  {
                    "nr": 2,
                    "box": {
                      "sku": "b2",
                      "label": "label b2",
                      "typedCost": "b2:202"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "sku": "c3",
                      "label": "label c3",
                      "typedCost": "c3:103"
                    }
                  },
                  {
                    "nr": 4,
                    "box": {
                      "sku": "t4",
                      "label": "label t4"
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
                      "sku": "b2",
                      "label": "label b2",
                      "typedCost": "b2:202"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "sku": "c3",
                      "label": "label c3",
                      "typedCost": "c3:103"
                    }
                  },
                  {
                    "nr": 4,
                    "box": {
                      "sku": "t4",
                      "label": "label t4"
                    }
                  },
                  {
                    "nr": 1,
                    "box": {
                      "sku": "c1",
                      "label": "label c1",
                      "typedCost": "c1:101"
                    }
                  }
                ]
              }
            }
            """
        ]);
    }

    [Fact]
    public async Task Execute_Should_ResolveLabelOfEveryBox_When_TwoOfThreeTypesSelectRequiringField()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr box { sku label ... on Crate { boxCost } ... on Tin { boxCost } } } }");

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
                      "sku": "c1",
                      "label": "label c1",
                      "boxCost": "c1:101"
                    }
                  },
                  {
                    "nr": 2,
                    "box": {
                      "sku": "b2",
                      "label": "label b2"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "sku": "c3",
                      "label": "label c3",
                      "boxCost": "c3:103"
                    }
                  },
                  {
                    "nr": 4,
                    "box": {
                      "sku": "t4",
                      "label": "label t4",
                      "boxCost": "t4:304"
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
                      "sku": "b2",
                      "label": "label b2"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "sku": "c3",
                      "label": "label c3",
                      "boxCost": "c3:103"
                    }
                  },
                  {
                    "nr": 4,
                    "box": {
                      "sku": "t4",
                      "label": "label t4",
                      "boxCost": "t4:304"
                    }
                  },
                  {
                    "nr": 1,
                    "box": {
                      "sku": "c1",
                      "label": "label c1",
                      "boxCost": "c1:101"
                    }
                  }
                ]
              }
            }
            """
        ]);
    }

    [Fact]
    public async Task Execute_Should_ResolveLabelOfEveryBox_When_CrateFieldRequiresNestedObject()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr box { sku label ... on Crate { crateOnly dimsCost } } } }");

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
                      "sku": "c1",
                      "label": "label c1",
                      "crateOnly": "crate c1",
                      "dimsCost": "c1:11"
                    }
                  },
                  {
                    "nr": 2,
                    "box": {
                      "sku": "b2",
                      "label": "label b2"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "sku": "c3",
                      "label": "label c3",
                      "crateOnly": "crate c3",
                      "dimsCost": "c3:13"
                    }
                  },
                  {
                    "nr": 4,
                    "box": {
                      "sku": "t4",
                      "label": "label t4"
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
                      "sku": "b2",
                      "label": "label b2"
                    }
                  },
                  {
                    "nr": 3,
                    "box": {
                      "sku": "c3",
                      "label": "label c3",
                      "crateOnly": "crate c3",
                      "dimsCost": "c3:13"
                    }
                  },
                  {
                    "nr": 4,
                    "box": {
                      "sku": "t4",
                      "label": "label t4"
                    }
                  },
                  {
                    "nr": 1,
                    "box": {
                      "sku": "c1",
                      "label": "label c1",
                      "crateOnly": "crate c1",
                      "dimsCost": "c1:11"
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
                .AddType<Orders.Bag>()
                .AddType<Orders.Tin>(),
            configureServices: services => services.AddSingleton<RotatingOrderNumbers>());
        var shipping = CreateSourceSchema(
            "shipping",
            builder => builder
                .AddApolloFederation()
                .AddQueryType<Shipping.Query>(d => d.Name("Query"))
                .AddType<Shipping.IBox>()
                .AddType<Shipping.Crate>()
                .AddType<Shipping.Bag>()
                .AddType<Shipping.Tin>());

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

    // Returns the order numbers 1 to 4, rotated by one more position on every call.
    public sealed class RotatingOrderNumbers
    {
        private int _calls = -1;

        public IEnumerable<int> Next()
        {
            var shift = Interlocked.Increment(ref _calls) % 4;
            return Enumerable.Range(0, 4).Select(i => ((i + shift) % 4) + 1);
        }
    }

    // orders holds the boxes c1, b2, c3 and t4 with their weights and dimensions.
    public static class Orders
    {
        public sealed class Query
        {
            public IEnumerable<Order> GetOrders([Service] RotatingOrderNumbers numbers)
                => numbers.Next().Select(nr => new Order(nr));
        }

        public sealed record Order(int Nr)
        {
            public IBox Box => Nr switch
            {
                2 => new Bag("b2"),
                4 => new Tin("t4"),
                _ => new Crate($"c{Nr}")
            };
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string Sku { get; }
        }

        public sealed record Dims(int? W, int? H);

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            public int? Weight => 100 + Number(Sku);

            public Dims? Dims => new(10 + Number(Sku), 20 + Number(Sku));
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public int? Weight => 200 + Number(Sku);
        }

        [EntityKey("sku")]
        public sealed record Tin(string Sku) : IBox
        {
            public int? Weight => 300 + Number(Sku);
        }

        private static int Number(string sku) => int.Parse(sku[1..]);
    }

    // shipping keys the interface Box and reports in each cost the value its representation carried.
    public static class Shipping
    {
        public sealed class Query;

        [InterfaceType("Box")]
        [Key("sku")]
        public interface IBox
        {
            string Sku { get; }

            string Label { get; }

            [ReferenceResolver]
            static IBox ResolveReference(string sku, IResolverContext context)
            {
                var data = context.GetLocalStateOrDefault<ObjectValueNode>("data");
                var weight = GetField(data, "weight") is IntValueNode w ? w.ToInt32() : (int?)null;
                var dimsWidth = GetField(GetField(data, "dims") as ObjectValueNode, "w") is IntValueNode d
                    ? d.ToInt32()
                    : (int?)null;

                return sku[0] switch
                {
                    'c' => new Crate { Sku = sku, Weight = weight, Dims = new Dims { W = dimsWidth } },
                    'b' => new Bag { Sku = sku, Weight = weight },
                    _ => new Tin { Sku = sku, Weight = weight }
                };
            }

            private static IValueNode? GetField(ObjectValueNode? value, string name)
                => value?.Fields.FirstOrDefault(f => f.Name.Value == name)?.Value;
        }

        [GraphQLName("Dims")]
        public sealed class Dims
        {
            [External]
            public int? W { get; set; }
        }

        [GraphQLName("Crate")]
        [Key("sku")]
        public sealed class Crate : IBox
        {
            public required string Sku { get; init; }

            [External]
            public int? Weight { get; set; }

            [External]
            public Dims? Dims { get; set; }

            public string Label => "label " + Sku;

            public string CrateOnly => "crate " + Sku;

            [Requires("weight")]
            public string GetBoxCost() => $"{Sku}:{Weight}";

            [Requires("... on Crate { weight }")]
            public string GetTypedCost() => $"{Sku}:{Weight}";

            [Requires("dims { w }")]
            public string GetDimsCost() => $"{Sku}:{Dims?.W}";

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

            public string Label => "label " + Sku;

            public string BagOnly => "bag " + Sku;

            [Requires("weight")]
            public string GetBoxCost() => $"{Sku}:{Weight}";

            [Requires("weight")]
            public string GetTypedCost() => $"{Sku}:{Weight}";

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

            public string Label => "label " + Sku;

            [Requires("weight")]
            public string GetBoxCost() => $"{Sku}:{Weight}";

            [ReferenceResolver]
            public static Tin ResolveReference(string sku) => new() { Sku = sku };
        }
    }
}
