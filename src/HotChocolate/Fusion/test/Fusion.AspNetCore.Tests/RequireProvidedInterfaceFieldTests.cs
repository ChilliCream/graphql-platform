using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireProvidedInterfaceFieldTests : FusionTestBase
{
    private static readonly Uri s_url = new("http://localhost:5000/graphql");

    [Fact]
    public async Task Require_Should_ReadProvidedFieldOfEachType_When_InterfaceDoesNotHaveIt()
    {
        // arrange
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b.AddQueryType<Orders.Query>().AddType<Orders.Book>().AddType<Orders.Film>())),
                ("shipping", CreateSourceSchema(
                    "shipping",
                    b => b.AddQueryType<Shipping.Query>().AddType<Shipping.IMedia>())),
                ("inventory", CreateSourceSchema("inventory", b => b.AddQueryType<Inventory.Query>()))
            ],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                media {
                  sku
                  shippingCost
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    // The media of order N is the book sN, or the film s2. orders serves only the weights it provides.
    public static class Orders
    {
        public sealed class Query
        {
            public List<Order> GetOrders() => [new(1), new(2), new(3)];
        }

        public sealed record Order([property: GraphQLIgnore] int Number)
        {
            [Provides("... on Book { weight } ... on Film { weight }")]
            public IMedia GetMedia() => Number == 2 ? new Film("s2", 2) : new Book($"s{Number}", Number);
        }

        [InterfaceType("Media")]
        public interface IMedia
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Book(string Sku, [property: ExternalField] int? Weight) : IMedia;

        [EntityKey("sku")]
        public sealed record Film(string Sku, [property: ExternalField] int? Weight) : IMedia;
    }

    // inventory serves the weight N of everything.
    public static class Inventory
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Book? GetBookBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Film? GetFilmBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Book(string Sku)
        {
            public int? Weight => GetNumber(Sku);
        }

        [EntityKey("sku")]
        public sealed record Film(string Sku)
        {
            public int? Weight => GetNumber(Sku);
        }
    }

    // shipping computes the cost 10 * N + weight of a book and 100 * N + weight of a film.
    public static class Shipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Book? GetBookBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Film? GetFilmBySku(string sku) => new(sku);
        }

        [InterfaceType("Media")]
        public interface IMedia
        {
            int? GetShippingCost(int? weight);
        }

        [EntityKey("sku")]
        public sealed record Book(string Sku) : IMedia
        {
            public int? GetShippingCost([Require("weight")] int? weight)
                => (10 * GetNumber(Sku)) + weight;
        }

        [EntityKey("sku")]
        public sealed record Film(string Sku) : IMedia
        {
            public int? GetShippingCost([Require("weight")] int? weight)
                => (100 * GetNumber(Sku)) + weight;
        }
    }

    private static int GetNumber(string sku) => int.Parse(sku[1..]);
}
