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

public sealed class ApolloListRequiresTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_SendFieldsOfBothRequirements_When_TwoFieldsRequireFieldsOfTheSameList()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(failingSku: null);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { box { sku costPW costPH } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "box": {
                      "sku": "c1",
                      "costPW": "c1:[{ h: 81, w: 71 }, { h: 181, w: 171 }]",
                      "costPH": "c1:[{ h: 81, w: 71 }, { h: 181, w: 171 }]"
                    }
                  },
                  {
                    "box": {
                      "sku": "c2",
                      "costPW": "c2:[{ h: 82, w: 72 }, { h: 182, w: 172 }]",
                      "costPH": "c2:[{ h: 82, w: 72 }, { h: 182, w: 172 }]"
                    }
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_SendSharedFieldOnce_When_TwoRequirementsReadOverlappingFieldsOfTheList()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(failingSku: null);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { box { sku costPWU costPHU } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "box": {
                      "sku": "c1",
                      "costPWU": "c1:[{ h: 81, u: 91, w: 71 }, { h: 181, u: 191, w: 171 }]",
                      "costPHU": "c1:[{ h: 81, u: 91, w: 71 }, { h: 181, u: 191, w: 171 }]"
                    }
                  },
                  {
                    "box": {
                      "sku": "c2",
                      "costPWU": "c2:[{ h: 82, u: 92, w: 72 }, { h: 182, u: 192, w: 172 }]",
                      "costPHU": "c2:[{ h: 82, u: 92, w: 72 }, { h: 182, u: 192, w: 172 }]"
                    }
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_SendFieldsOfBothRequirements_When_RequiringFieldsAreDeferred()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(failingSku: null);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            "{ order(nr: 1) { box { sku parts { w } ... @defer { costPW costPH } } } }");

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        var rawBody = await result.HttpResponseMessage.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        rawBody.MatchSnapshot();
    }

    [Fact]
    public async Task Execute_Should_SkipOnlyTheEntity_When_FieldOfAnItemFails()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(failingSku: "c2");
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { box { sku costPW costPH } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "box": {
                      "sku": "c1",
                      "costPW": "c1:[{ h: 81, w: 71 }, { h: 181, w: 171 }]",
                      "costPH": "c1:[{ h: 81, w: 71 }, { h: 181, w: 171 }]"
                    }
                  },
                  {
                    "box": {
                      "sku": "c2",
                      "costPW": null,
                      "costPH": null
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "The field h of c2 failed.",
                  "path": [
                    "orders",
                    1,
                    "box",
                    "parts",
                    0,
                    "h"
                  ]
                },
                {
                  "message": "The field h of c2 failed.",
                  "path": [
                    "orders",
                    1,
                    "box",
                    "parts",
                    1,
                    "h"
                  ]
                }
              ]
            }
            """);
    }

    private async Task<Gateway> CreateGatewayAsync(string? failingSku)
    {
        var orders = CreateSourceSchema(
            "orders",
            builder => builder
                .AddQueryType<Orders.Query>()
                .AddType<Orders.Crate>(),
            configureServices: services => services.AddSingleton(new Orders.FailingSku(failingSku)));
        var shipping = CreateSourceSchema(
            "shipping",
            builder => builder
                .AddApolloFederation()
                .AddQueryType<Shipping.Query>(d => d.Name("Query"))
                .AddType<Shipping.Crate>());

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

    // orders holds the crates c1 and c2, each with two parts whose fields differ.
    public static class Orders
    {
        // The crate whose parts fail to resolve h, or null when every part resolves.
        public sealed record FailingSku(string? Sku);

        public sealed class Query
        {
            public IEnumerable<Order> GetOrders() => [new(1), new(2)];

            public Order GetOrder(int nr) => new(nr);
        }

        public sealed record Order(int Nr)
        {
            public Crate Box => new($"c{Nr}");
        }

        // A part of the crate sku; offset 0 or 100 sets its w, h and u.
        public sealed class Part(string sku, int offset)
        {
            public int? W => 70 + offset;

            public int? U => 90 + offset;

            public int? GetH([Service] FailingSku failingSku)
                => string.Equals(failingSku.Sku, sku, StringComparison.Ordinal)
                    ? throw new GraphQLException($"The field h of {sku} failed.")
                    : 80 + offset;
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku)
        {
            public Part[]? Parts
            {
                get
                {
                    var n = int.Parse(Sku[1..]);
                    return [new(Sku, n), new(Sku, 100 + n)];
                }
            }
        }
    }

    // shipping reports in each cost the parts its representation carried.
    public static class Shipping
    {
        public sealed class Query;

        [GraphQLName("Part")]
        public sealed class Part
        {
            [External]
            public int? W { get; set; }

            [External]
            public int? H { get; set; }

            [External]
            public int? U { get; set; }
        }

        [GraphQLName("Crate")]
        [Key("sku")]
        public sealed class Crate
        {
            public required string Sku { get; init; }

            [GraphQLIgnore]
            public string ReceivedParts { get; init; } = "";

            [External]
            public Part[]? Parts { get; set; }

            [Requires("parts { w }")]
            public string GetCostPW() => Sku + ":" + ReceivedParts;

            [Requires("parts { h }")]
            public string GetCostPH() => Sku + ":" + ReceivedParts;

            [Requires("parts { w u }")]
            public string GetCostPWU() => Sku + ":" + ReceivedParts;

            [Requires("parts { h u }")]
            public string GetCostPHU() => Sku + ":" + ReceivedParts;

            [ReferenceResolver]
            public static Crate ResolveReference(string sku, IResolverContext context)
            {
                var data = context.GetLocalStateOrDefault<ObjectValueNode>("data");
                var parts = data?.Fields.FirstOrDefault(f => f.Name.Value == "parts")?.Value;
                return new Crate { Sku = sku, ReceivedParts = parts?.ToString(indented: false) ?? "absent" };
            }
        }
    }
}
