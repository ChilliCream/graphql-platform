using HotChocolate.ApolloFederation.Resolvers;
using HotChocolate.ApolloFederation.Types;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;
using ListFixture = HotChocolate.Fusion.ApolloListRequiresTypeConditionTests;

namespace HotChocolate.Fusion;

public sealed class ApolloRepresentationConditionsTests : FusionTestBase
{
    [Theory]
    [InlineData("costBW costH")]
    [InlineData("costH costBW")]
    public async Task Execute_Should_SkipOnlyTheNonMatchingField_When_AnItemHasAnotherType(string fields)
    {
        // arrange
        using var gateway = await CreateListGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        // act
        using var response = await PostAsync(client, "{ orders { box { sku label " + fields + " } } }");

        // assert
        Assert.Equal(default, response.Errors);
        var boxes = response.Data.GetProperty("orders").EnumerateArray().Select(x => x.GetProperty("box")).ToArray();
        Assert.Equal(["label c1", "label c2", "label c3", "label c4"],
            boxes.Select(box => box.GetProperty("label").GetString()));
        Assert.Equal(["c1:11", "c2:absent,12", "c3:absent", "c4:"],
            boxes.Select(box => box.GetProperty("costBW").GetString()));
        Assert.Equal(["c1:21", "c2:42,22", "c3:43", "c4:"],
            boxes.Select(box => box.GetProperty("costH").GetString()));
    }

    [Theory]
    [InlineData("costDW costBDH")]
    [InlineData("costBDH costDW")]
    public async Task Execute_Should_MergeItemObjectFields_When_OnlyOneRequirementHasATypeCondition(string fields)
    {
        // arrange
        using var gateway = await CreateListGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        // act
        using var response = await PostAsync(client, "{ orders { box { sku label " + fields + " } } }");

        // assert
        Assert.Equal(default, response.Errors);
        var boxes = response.Data.GetProperty("orders").EnumerateArray().Select(x => x.GetProperty("box")).ToArray();
        Assert.Equal(["label c1", "label c2", "label c3", "label c4"],
            boxes.Select(box => box.GetProperty("label").GetString()));
        Assert.Equal(["c1:111", "c2:132,112", "c3:133", "c4:"],
            boxes.Select(box => box.GetProperty("costDW").GetString()));
        Assert.Equal(["c1:121", "c2:absent,122", "c3:absent", "c4:"],
            boxes.Select(box => box.GetProperty("costBDH").GetString()));
    }

    [Theory]
    [InlineData("... on Crate { cost } ... on Bag { cost }")]
    [InlineData("... on Bag { cost } ... on Crate { cost }")]
    public async Task Execute_Should_ProjectDifferentObjectFields_When_RequirementsBelongToDifferentTypes(string fields)
    {
        // arrange
        using var orders = CreateSourceSchema(
            "orders",
            builder => builder.AddQueryType<Orders.Query>().AddType<Orders.Crate>().AddType<Orders.Bag>());
        using var shipping = CreateSourceSchema(
            "shipping",
            builder => builder
                .AddApolloFederation()
                .AddQueryType<Shipping.Query>()
                .AddType<Shipping.IBox>()
                .AddType<Shipping.Crate>()
                .AddType<Shipping.Bag>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("orders", orders), ("shipping", shipping)],
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        // act
        using var response = await PostAsync(client, "{ boxes { sku label " + fields + " } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "boxes": [
                  {
                    "sku": "c1",
                    "label": "label c1",
                    "cost": "{ w: 11 }"
                  },
                  {
                    "sku": "b2",
                    "label": "label b2",
                    "cost": "{ h: 42 }"
                  }
                ]
              }
            }
            """);
    }

    private async Task<Gateway> CreateListGatewayAsync()
    {
        var orders = CreateSourceSchema(
            "orders",
            builder => builder
                .AddQueryType<ListFixture.Orders.Query>()
                .AddType<ListFixture.Orders.Crate>()
                .AddType<ListFixture.Orders.Bolt>()
                .AddType<ListFixture.Orders.Nut>(),
            configureServices: services => services
                .AddSingleton<ListFixture.RotatingOrderNumbers>()
                .AddSingleton(new ListFixture.Orders.NullDims([])));
        var shipping = CreateSourceSchema(
            "shipping",
            builder => builder
                .AddApolloFederation()
                .AddQueryType<ListFixture.Shipping.Query>(d => d.Name("Query"))
                .AddType<ListFixture.Shipping.Crate>()
                .AddType<ListFixture.Shipping.IPiece>()
                .AddType<ListFixture.Shipping.Bolt>()
                .AddType<ListFixture.Shipping.Nut>());
        return await CreateCompositeSchemaAsync(
            [("orders", orders), ("shipping", shipping)],
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false);
    }

    private static async Task<OperationResult> PostAsync(GraphQLHttpClient client, string query)
    {
        using var result = await client.PostAsync(
            new OperationRequest(query),
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);
        return await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
    }

    public static class Orders
    {
        public sealed class Query
        {
            public IBox[] Boxes => [new Crate("c1"), new Bag("b2")];
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            public Dims? Dims => new(11, 21);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public Dims? Dims => new(32, 42);
        }

        public sealed record Dims(int? W, int? H);
    }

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
                var dims = data?.Fields.FirstOrDefault(f => f.Name.Value == "dims")?.Value.ToString();
                return sku == "c1" ? new Crate { Sku = sku, Received = dims } : new Bag { Sku = sku, Received = dims };
            }
        }

        [GraphQLName("Crate")]
        [Key("sku")]
        public sealed class Crate : IBox
        {
            public required string Sku { get; init; }

            [GraphQLIgnore]
            public string? Received { get; init; }

            [External]
            public Dims? Dims { get; set; }

            public string Label => "label " + Sku;

            [Requires("dims { w }")]
            public string? GetCost() => Received;

            [ReferenceResolver]
            public static Crate ResolveReference(string sku) => new() { Sku = sku };
        }

        [GraphQLName("Bag")]
        [Key("sku")]
        public sealed class Bag : IBox
        {
            public required string Sku { get; init; }

            [GraphQLIgnore]
            public string? Received { get; init; }

            [External]
            public Dims? Dims { get; set; }

            public string Label => "label " + Sku;

            [Requires("dims { h }")]
            public string? GetCost() => Received;

            [ReferenceResolver]
            public static Bag ResolveReference(string sku) => new() { Sku = sku };
        }

        public sealed class Dims
        {
            [External]
            public int? W { get; set; }

            [External]
            public int? H { get; set; }
        }
    }
}
