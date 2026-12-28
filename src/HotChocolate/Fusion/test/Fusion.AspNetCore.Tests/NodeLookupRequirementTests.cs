using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class NodeLookupRequirementTests : FusionTestBase
{
    private const string LabelQuery =
        """
        query($a: Boolean!, $b: Boolean!) {
          node(id: "SXRlbTox") {
            ... on Item {
              x: stock @skip(if: $a) @include(if: $b)
              y: label @include(if: $b)
            }
          }
        }
        """;

    [Fact]
    public async Task Node_Should_ReturnRequiringField_When_LookupOfOtherSchemaReturnsInterface()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            LabelQuery,
            variables: new Dictionary<string, object?> { ["a"] = false, ["b"] = true });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Should_OmitRequiringField_When_RequiringFieldIsExcluded()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            LabelQuery,
            variables: new Dictionary<string, object?> { ["a"] = false, ["b"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Should_ReturnRequiringField_When_FragmentAlsoSelectsFieldOfLookupSchema()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              node(id: "SXRlbTox") {
                ... on Item {
                  stock
                  label
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    private async Task<Gateway> CreateGatewayAsync()
        => await CreateCompositeSchemaAsync(
            [
                ("b", CreateSourceSchema("b", s => s.AddQueryType<B.Query>().AddType<B.Item>())),
                ("c", CreateSourceSchema("c", s => s.AddQueryType<C.Query>().AddType<C.Item>()))
            ],
            enableGlobalObjectIdentification: false);

    public static class B
    {
        public sealed class Query
        {
            [Lookup, Shareable]
            public INode? GetNode([GraphQLType<NonNullType<IdType>>] string id) => new Item(id);
        }

        [InterfaceType("Node")]
        public interface INode
        {
            [GraphQLType<NonNullType<IdType>>]
            string Id { get; }
        }

        [EntityKey("id")]
        public sealed record Item([property: GraphQLType<NonNullType<IdType>>] string Id) : INode
        {
            public string? OwnerName => "owner-" + Id;

            public string? Stock => "stock-" + Id;
        }
    }

    public static class C
    {
        public sealed class Query
        {
            [Lookup, Shareable]
            public INode? GetNode([GraphQLType<NonNullType<IdType>>] string id) => new Item(id);
        }

        [InterfaceType("Node")]
        public interface INode
        {
            [GraphQLType<NonNullType<IdType>>]
            string Id { get; }
        }

        [EntityKey("id")]
        public sealed record Item([property: GraphQLType<NonNullType<IdType>>] string Id) : INode
        {
            public string? Title => "title-" + Id;

            public string? GetLabel([Require("ownerName")] string? name) => "label-" + Id + ":" + name;
        }
    }
}
