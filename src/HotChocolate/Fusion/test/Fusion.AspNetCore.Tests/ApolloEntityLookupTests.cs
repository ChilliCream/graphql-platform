using System.Text.Json;
using HotChocolate.ApolloFederation.Resolvers;
using HotChocolate.ApolloFederation.Types;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class ApolloEntityLookupTests : FusionTestBase
{
    [Fact]
    public async Task ApolloEntityLookup_Should_ForwardClientVariable_When_VariableIsNamedRepresentations()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query($representations: String!) {
              products {
                label(prefix: $representations)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["representations"] = "Product" });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await AssertAndMatchSnapshotAsync(
            gateway,
            request,
            result,
            results =>
            {
                var response = Assert.Single(results);
                Assert.Equal(JsonValueKind.Undefined, response.Errors.ValueKind);
                Assert.Equal(
                    """
                    {"products":[{"label":"Product 1"},{"label":"Product 2"}]}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task ApolloEntityLookup_Should_ForwardClientVariable_When_BatchedLookupUsesRepresentations()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query($representations: String!) {
              products {
                label(prefix: $representations)
              }
              brands {
                name
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["representations"] = "Product" });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await AssertAndMatchSnapshotAsync(
            gateway,
            request,
            result,
            results =>
            {
                var response = Assert.Single(results);
                Assert.Equal(JsonValueKind.Undefined, response.Errors.ValueKind);
            });
    }

    private async Task<Gateway> CreateGatewayAsync()
    {
        var catalog = CreateSourceSchema(
            "catalog",
            b => b.AddApolloFederation().AddQueryType<Catalog.Query>());

        var labels = CreateSourceSchema(
            "labels",
            b => b
                .AddApolloFederation()
                .AddQueryType(d => d.Name("Query"))
                .AddType<Labels.Product>()
                .AddType<Labels.Brand>());

        return await CreateCompositeSchemaAsync(
            [
                ("catalog", catalog),
                ("labels", labels)
            ],
            enableGlobalObjectIdentification: false);
    }

    public static class Catalog
    {
        public sealed class Query
        {
            public Product[] GetProducts() => [new(1), new(2)];

            public Brand[] GetBrands() => [new(1), new(2)];
        }

        [Key("id")]
        public sealed record Product(int Id)
        {
            [ReferenceResolver]
            public static Product ResolveReference(int id) => new(id);
        }

        [Key("id")]
        public sealed record Brand(int Id)
        {
            [ReferenceResolver]
            public static Brand ResolveReference(int id) => new(id);
        }
    }

    public static class Labels
    {
        [Key("id")]
        public sealed record Product(int Id)
        {
            public string GetLabel(string prefix) => $"{prefix} {Id}";

            [ReferenceResolver]
            public static Product ResolveReference(int id) => new(id);
        }

        [Key("id")]
        public sealed record Brand(int Id)
        {
            public string GetName() => $"Brand {Id}";

            [ReferenceResolver]
            public static Brand ResolveReference(int id) => new(id);
        }
    }
}
