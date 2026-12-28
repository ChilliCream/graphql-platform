using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireTypeConditionTests : FusionTestBase
{
    private const string OwnerLabelQuery =
        """
        {
          items {
            id
            ownerLabel
          }
        }
        """;

    private const string DeferredOwnerLabelQuery =
        """
        {
          items {
            id
            ... @defer {
              ownerLabel
            }
          }
        }
        """;

    [Fact]
    public async Task Require_Should_ReturnNullWithoutError_When_TypeConditionDoesNotMatchNullableField()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<Catalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<NullableLabels.Query>()
                    .AddType<NullableLabels.Photo>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_NullItemWithError_When_TypeConditionDoesNotMatchNonNullField()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<NullableItemsCatalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<NonNullLabels.Query>()
                    .AddType<NonNullLabels.Photo>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_NullDataWithError_When_TypeConditionDoesNotMatchNonNullFieldInNonNullList()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<Catalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<NonNullLabels.Query>()
                    .AddType<NonNullLabels.Photo>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_NullEachItemWithError_When_NoItemMatchesTypeConditionOfNonNullField()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<NullableVideoItemsCatalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<NonNullLabels.Query>()
                    .AddType<NonNullLabels.Photo>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_NullDataWithError_When_NoItemMatchesTypeConditionOfNonNullFieldInNonNullList()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<VideoItemsCatalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<NonNullLabels.Query>()
                    .AddType<NonNullLabels.Photo>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_NullVideoItemWithErrorAndKeepNullItemWithoutError_When_ListHoldsNullItem()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<NullItemCatalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<NonNullLabels.Query>()
                    .AddType<NonNullLabels.Photo>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_NullEachItemWithItsOwnError_When_PhotoLookupSchemaIsOffline()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>(), isOffline: true),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<NullableItemsCatalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<NonNullLabels.Query>()
                    .AddType<NonNullLabels.Photo>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_NullItemWithError_When_OnlyOneOfTwoRequirementsSelectsValue()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<TitledItemsCatalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<TitledLabels.Query>()
                    .AddType<NonNullLabels.Photo>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_DeferNullItemWithError_When_TypeConditionDoesNotMatchNonNullField()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<CatalogWithoutItemLookup.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<NonNullLabels.Query>()
                    .AddType<NonNullLabels.Photo>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(DeferredOwnerLabelQuery);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
    }

    [Fact]
    public async Task Node_Should_ResolveAccountWithoutError_When_ChatBranchDoesNotRun()
    {
        // arrange
        using var gateway = await CreateNodeGatewayAsync();

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              node(id: "QWNjb3VudDox") {
                __typename
                ... on Account {
                  displayName
                }
                ... on Chat {
                  displayName
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Should_ResolveChatWithoutError_When_AccountBranchDoesNotRun()
    {
        // arrange
        using var gateway = await CreateNodeGatewayAsync();

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              node(id: "Q2hhdDox") {
                __typename
                ... on Account {
                  displayName
                }
                ... on Chat {
                  displayName
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    private async Task<Gateway> CreateNodeGatewayAsync()
    {
        var schemaA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              accountById(id: ID! @is(field: "id")): Account @lookup @internal
            }

            interface Node {
              id: ID!
              displayName(requirement: String): String!
            }

            type Account implements Node @key(fields: "id") {
              id: ID!
              accountRequirement: String! @external
              displayName(
                requirement: String @require(field: "accountRequirement"))
                : String!
            }

            type Chat implements Node @key(fields: "chatId") {
              id: ID! @shareable
              chatId: ID!
              chatRequirement: String!
              displayName(requirement: String): String! @external
            }
            """);
        var schemaB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              chatById(chatId: ID! @is(field: "chatId")): Chat @lookup @internal
            }

            interface Node {
              id: ID!
              displayName(requirement: String): String!
            }

            type Account implements Node @key(fields: "id") {
              id: ID!
              accountRequirement: String!
              displayName(requirement: String): String! @external
            }

            type Chat implements Node @key(fields: "chatId") {
              id: ID! @shareable
              chatId: ID!
              chatRequirement: String! @external
              displayName(
                requirement: String @require(field: "chatRequirement"))
                : String!
            }
            """);

        return await CreateCompositeSchemaAsync([("A", schemaA), ("B", schemaB)]);
    }

    private Task<Gateway> CreateGatewayAsync(TestServer c, TestServer r)
        => CreateGatewayAsync(CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()), c, r);

    private Task<Gateway> CreateGatewayAsync(TestServer b, TestServer c, TestServer r)
        => CreateCompositeSchemaAsync(
            [
                ("b", b),
                ("c", c),
                ("r", r)
            ],
            enableGlobalObjectIdentification: false);

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    // c lists i1 with the photo m1 and i2 with the video m2.
    public static class Catalog
    {
        public sealed class Query
        {
            public List<Item> GetItems() => [new("i1"), new("i2")];

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public IMedia? GetMedia() => Id == "i1" ? new Photo("m1") : new Video("m2");
        }

        [InterfaceType("Media")]
        public interface IMedia
        {
            string Id { get; }

            Owner? Owner { get; }
        }

        [EntityKey("id")]
        public sealed record Photo(string Id) : IMedia
        {
            [ExternalField]
            public Owner? Owner => null;
        }

        public sealed record Video(string Id) : IMedia
        {
            public Owner? Owner => new("o2", "Ada");
        }

        [EntityKey("id")]
        public sealed record Owner(string Id, [property: Shareable] string? Name);
    }

    // Like Catalog, with items as a nullable list of nullable items.
    public static class NullableItemsCatalog
    {
        public sealed class Query
        {
            public List<Catalog.Item?>? GetItems() => [new("i1"), new("i2")];

            [Lookup]
            [Internal]
            public Catalog.Item? GetItemById(string id) => new(id);
        }
    }

    // c lists only the videos i2 and i3, as a nullable list of nullable items.
    public static class NullableVideoItemsCatalog
    {
        public sealed class Query
        {
            public List<Catalog.Item?>? GetItems() => [new("i2"), new("i3")];

            [Lookup]
            [Internal]
            public Catalog.Item? GetItemById(string id) => new(id);
        }
    }

    // c lists only the videos i2 and i3.
    public static class VideoItemsCatalog
    {
        public sealed class Query
        {
            public List<Catalog.Item> GetItems() => [new("i2"), new("i3")];

            [Lookup]
            [Internal]
            public Catalog.Item? GetItemById(string id) => new(id);
        }
    }

    // c lists i1 with the photo m1, i2 with the video m2 and a null item.
    public static class NullItemCatalog
    {
        public sealed class Query
        {
            public List<Catalog.Item?>? GetItems() => [new("i1"), new("i2"), null];

            [Lookup]
            [Internal]
            public Catalog.Item? GetItemById(string id) => new(id);
        }
    }

    // c lists i1 with the photo m1 and i2 with the video m2, and has no lookup for Item.
    public static class CatalogWithoutItemLookup
    {
        public sealed class Query
        {
            public List<Catalog.Item?>? GetItems() => [new("i1"), new("i2")];
        }
    }

    // b serves the owner Ola of the photo m1.
    public static class Provider
    {
        public sealed class Query
        {
            [Lookup]
            public Photo? GetPhotoById(string id) => new(id);

            [Lookup]
            public Owner? GetOwnerById(string id) => new(id, id == "o1" ? "Ola" : "Ada");
        }

        [EntityKey("id")]
        public sealed record Photo(string Id)
        {
            public Owner? Owner => new("o1", "Ola");
        }

        [EntityKey("id")]
        public sealed record Owner(string Id, [property: Shareable] string? Name);
    }

    // r serves the nullable Item.ownerLabel from the owner name of a photo.
    public static class NullableLabels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            [ExternalField]
            public IMedia? Media => null;

            public string? GetOwnerLabel([Require("media<Photo>.owner.name")] string? name)
                => name is null ? "no owner name received" : $"Owner {name}";
        }

        [InterfaceType("Media")]
        public interface IMedia
        {
            [GraphQLType<ObjectType<Owner>>]
            Owner? Owner { get; }
        }

        public sealed record Photo : IMedia
        {
            [ExternalField]
            [GraphQLType<ObjectType<Owner>>]
            public Owner? Owner => null;
        }

        public sealed record Owner
        {
            [ExternalField]
            [GraphQLType<StringType>]
            public string? Name => null;
        }
    }

    // Like NullableItemsCatalog, with a title for each item.
    public static class TitledItemsCatalog
    {
        public sealed class Query
        {
            public List<Item?>? GetItems() => [new("i1"), new("i2")];

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public string? Title => "Title of " + Id;

            public Catalog.IMedia? GetMedia() => Id == "i1" ? new Catalog.Photo("m1") : new Catalog.Video("m2");
        }
    }

    // r serves the non-null Item.ownerLabel from the owner name of a photo and the title of the item.
    public static class TitledLabels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            [ExternalField]
            public NonNullLabels.IMedia? Media => null;

            [ExternalField]
            [GraphQLType<StringType>]
            public string? Title => null;

            public string GetOwnerLabel(
                [Require("media<Photo>.owner.name")] string? name,
                [Require("title")] string? title)
                => $"Owner {name ?? "none"}, {title ?? "no title"}";
        }
    }

    // r serves the non-null Item.ownerLabel from the owner name of a photo.
    public static class NonNullLabels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            [ExternalField]
            public IMedia? Media => null;

            public string GetOwnerLabel([Require("media<Photo>.owner.name")] string? name)
                => name is null ? "no owner name received" : $"Owner {name}";
        }

        [InterfaceType("Media")]
        public interface IMedia
        {
            [GraphQLType<ObjectType<Owner>>]
            Owner? Owner { get; }
        }

        public sealed record Photo : IMedia
        {
            [ExternalField]
            [GraphQLType<ObjectType<Owner>>]
            public Owner? Owner => null;
        }

        public sealed record Owner
        {
            [ExternalField]
            [GraphQLType<StringType>]
            public string? Name => null;
        }
    }
}
