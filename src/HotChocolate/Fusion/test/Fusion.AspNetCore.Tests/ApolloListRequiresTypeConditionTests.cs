using System.Text;
using System.Text.Json;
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

public sealed class ApolloListRequiresTypeConditionTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_ResolveEveryCrate_When_FirstRequirementReadsItemsInTypeFragment()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(nullDimsSkus: []);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { box { sku label costBW costH } } }");

        // act
        // every call returns the orders rotated by one more position
        using var first = await PostAsync(client, request);
        using var second = await PostAsync(client, request);

        // assert
        Assert.Equal(
            "c1 label c1 c1:21 | c2 label c2 c2:42,22 | c3 label c3 c3:43 | c4 label c4 c4:",
            Render(first, "costH"));
        Assert.Equal(
            "c2 label c2 c2:42,22 | c3 label c3 c3:43 | c4 label c4 c4: | c1 label c1 c1:21",
            Render(second, "costH"));
    }

    [Fact]
    public async Task Execute_Should_ResolveEveryCrate_When_FirstRequirementReadsItemObjectsInTypeFragment()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(nullDimsSkus: []);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { box { sku label costBDH costDW } } }");

        // act
        // every call returns the orders rotated by one more position
        using var first = await PostAsync(client, request);
        using var second = await PostAsync(client, request);

        // assert
        Assert.Equal(
            "c1 label c1 c1:111 | c2 label c2 c2:132,112 | c3 label c3 c3:133 | c4 label c4 c4:",
            Render(first, "costDW"));
        Assert.Equal(
            "c2 label c2 c2:132,112 | c3 label c3 c3:133 | c4 label c4 c4: | c1 label c1 c1:111",
            Render(second, "costDW"));
    }

    [Fact]
    public async Task Execute_Should_ResolveEveryCrate_When_ObjectOfItemReadByFirstRequirementIsNull()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(nullDimsSkus: ["c1", "c2"]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { box { sku label costDW costH } } }");

        // act
        // every call returns the orders rotated by one more position
        using var first = await PostAsync(client, request);
        using var second = await PostAsync(client, request);

        // assert
        Assert.Equal(
            "c1 label c1 c1:21 | c2 label c2 c2:42,22 | c3 label c3 c3:43 | c4 label c4 c4:",
            Render(first, "costH"));
        Assert.Equal(
            "c2 label c2 c2:42,22 | c3 label c3 c3:43 | c4 label c4 c4: | c1 label c1 c1:21",
            Render(second, "costH"));
    }

    private async Task<Gateway> CreateGatewayAsync(string[] nullDimsSkus)
    {
        var orders = CreateSourceSchema(
            "orders",
            builder => builder
                .AddQueryType<Orders.Query>()
                .AddType<Orders.Crate>()
                .AddType<Orders.Bolt>()
                .AddType<Orders.Nut>(),
            configureServices: services => services
                .AddSingleton<RotatingOrderNumbers>()
                .AddSingleton(new Orders.NullDims(nullDimsSkus)));
        var shipping = CreateSourceSchema(
            "shipping",
            builder => builder
                .AddApolloFederation()
                .AddQueryType<Shipping.Query>(d => d.Name("Query"))
                .AddType<Shipping.Crate>()
                .AddType<Shipping.IPiece>()
                .AddType<Shipping.Bolt>()
                .AddType<Shipping.Nut>());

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

    // Renders sku, label and one cost of every box in response order, or "no data", followed by any errors.
    private static string Render(OperationResult result, string costField)
    {
        var text = new StringBuilder();

        if (result.Data.ValueKind is not JsonValueKind.Object)
        {
            text.Append("no data");
        }
        else
        {
            foreach (var order in result.Data.GetProperty("orders").EnumerateArray())
            {
                var box = order.GetProperty("box");

                if (text.Length > 0)
                {
                    text.Append(" | ");
                }

                text.Append(box.GetProperty("sku").GetString());
                text.Append(' ').Append(box.GetProperty("label").GetString());
                text.Append(' ').Append(box.GetProperty(costField).GetString());
            }
        }

        if (result.Errors.ValueKind is not JsonValueKind.Undefined)
        {
            text.Append(" errors: ").Append(result.Errors.GetRawText());
        }

        return text.ToString();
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

    // orders holds the crates c1 [Bolt], c2 [Nut, Bolt], c3 [Nut] and c4 [] with their parts.
    public static class Orders
    {
        // The crates whose bolt has no dims.
        public sealed record NullDims(string[] Skus);

        public sealed class Query
        {
            public IEnumerable<Order> GetOrders([Service] RotatingOrderNumbers numbers)
                => numbers.Next().Select(nr => new Order(nr));
        }

        public sealed record Order(int Nr)
        {
            public Crate Box => new($"c{Nr}");
        }

        public sealed record Dims(int? W, int? H);

        [InterfaceType("Piece")]
        public interface IPiece
        {
            int? H { get; }

            Dims? Dims { get; }
        }

        public sealed record Bolt(int? W, int? H, Dims? Dims) : IPiece;

        public sealed record Nut(int? H, Dims? Dims) : IPiece;

        [EntityKey("sku")]
        public sealed record Crate(string Sku)
        {
            public IPiece[]? GetParts([Service] NullDims nullDims)
            {
                var n = int.Parse(Sku[1..]);
                var dims = nullDims.Skus.Contains(Sku) ? null : new Dims(110 + n, 120 + n);
                var bolt = new Bolt(10 + n, 20 + n, dims);
                var nut = new Nut(40 + n, new Dims(130 + n, 140 + n));
                return n switch
                {
                    1 => [bolt],
                    2 => [nut, bolt],
                    3 => [nut],
                    _ => []
                };
            }
        }
    }

    // shipping reports in each cost the values of one field that the parts of its representation carried.
    public static class Shipping
    {
        public sealed class Query;

        [GraphQLName("Dims")]
        public sealed class Dims
        {
            [External]
            public int? W { get; set; }

            [External]
            public int? H { get; set; }
        }

        [InterfaceType("Piece")]
        public interface IPiece
        {
            [External]
            int? H { get; }

            [External]
            Dims? Dims { get; }
        }

        [GraphQLName("Bolt")]
        public sealed class Bolt : IPiece
        {
            [External]
            public int? W { get; set; }

            [External]
            public int? H { get; set; }

            [External]
            public Dims? Dims { get; set; }
        }

        [GraphQLName("Nut")]
        public sealed class Nut : IPiece
        {
            [External]
            public int? H { get; set; }

            [External]
            public Dims? Dims { get; set; }
        }

        [GraphQLName("Crate")]
        [Key("sku")]
        public sealed class Crate
        {
            public required string Sku { get; init; }

            [GraphQLIgnore]
            public ListValueNode? ReceivedParts { get; init; }

            [External]
            [GraphQLType("[Piece!]")]
            public IPiece[]? Parts { get; set; }

            public string Label => "label " + Sku;

            [Requires("parts { h }")]
            public string GetCostH() => Cost(part => Field(part, "h"));

            [Requires("parts { ... on Bolt { w } }")]
            public string GetCostBW() => Cost(part => Field(part, "w"));

            [Requires("parts { dims { w } }")]
            public string GetCostDW() => Cost(part => Field(Field(part, "dims"), "w"));

            [Requires("parts { ... on Bolt { dims { h } } }")]
            public string GetCostBDH() => Cost(part => Field(Field(part, "dims"), "h"));

            [ReferenceResolver]
            public static Crate ResolveReference(string sku, IResolverContext context)
            {
                var data = context.GetLocalStateOrDefault<ObjectValueNode>("data");
                return new Crate { Sku = sku, ReceivedParts = Field(data, "parts") as ListValueNode };
            }

            private string Cost(Func<IValueNode?, IValueNode?> read)
                => Sku + ":" + (ReceivedParts is null
                    ? "absent"
                    : string.Join(",", ReceivedParts.Items.Select(p => read(p)?.ToString() ?? "absent")));

            private static IValueNode? Field(IValueNode? value, string name)
                => (value as ObjectValueNode)?.Fields.FirstOrDefault(f => f.Name.Value == name)?.Value;
        }
    }
}
