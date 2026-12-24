using System.Reflection;
using HotChocolate.ApolloFederation.Resolvers;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ApolloExternal = HotChocolate.ApolloFederation.Types.ExternalAttribute;
using ApolloKey = HotChocolate.ApolloFederation.Types.KeyAttribute;
using ApolloRequires = HotChocolate.ApolloFederation.Types.RequiresAttribute;
using ApolloShareable = HotChocolate.ApolloFederation.Types.ShareableAttribute;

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
    public async Task Require_Should_NullEachItemWithOneError_When_PhotoLookupFails()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<FailingProvider.Query>()),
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
    public async Task Require_Should_NullItemWithError_When_MediaIsNull()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<NullMediaCatalog.Query>()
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

    [Fact]
    public async Task Requires_Should_ResolveEachUser_When_ApolloTypeConditionDoesNotMatch()
    {
        // arrange
        var users = CreateSourceSchema(
            "users",
            b => b
                .AddApolloFederation()
                .AddQueryType<ApolloUsers.Query>()
                .AddType<ApolloUsers.HomeAddress>()
                .AddType<ApolloUsers.WorkAddress>());
        var labels = CreateSourceSchema(
            "labels",
            b => b
                .AddApolloFederation()
                .AddQueryType<ApolloLabels.Query>()
                .AddType<ApolloLabels.User>()
                .AddType<ApolloLabels.HomeAddress>()
                .AddType<ApolloLabels.WorkAddress>());

        using var gateway = await CreateCompositeSchemaAsync(
            [("users", users), ("labels", labels)],
            enableGlobalObjectIdentification: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              users {
                id
                country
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
            [("b", b), ("c", c), ("r", r)],
            enableGlobalObjectIdentification: false);

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    // c lists i1 with the photo m1, i2 with the video m2 and i4 without media.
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
            public IMedia? GetMedia()
                => Id switch
                {
                    "i1" => new Photo("m1"),
                    "i4" => null,
                    _ => new Video("m2")
                };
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

    // c lists i1 with the photo m1 and i4 without media.
    public static class NullMediaCatalog
    {
        public sealed class Query
        {
            public List<Catalog.Item?>? GetItems() => [new("i1"), new("i4")];

            [Lookup]
            [Internal]
            public Catalog.Item? GetItemById(string id) => new(id);
        }
    }

    // b fails the lookup of every photo.
    public static class FailingProvider
    {
        public sealed class Query
        {
            [Lookup]
            public Provider.Photo? GetPhotoById(string id)
                => throw new GraphQLException("Photo lookup failed.");

            [Lookup]
            public Provider.Owner? GetOwnerById(string id) => new(id, id == "o1" ? "Ola" : "Ada");
        }
    }

    // users lists u1 with the home address a1 and u2 with the work address a2.
    public static class ApolloUsers
    {
        public sealed class Query
        {
            public IEnumerable<User?> GetUsers() => [new() { Id = "u1" }, new() { Id = "u2" }];
        }

        [ApolloKey("id")]
        public sealed class User
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            [ApolloShareable]
            public IAddress? GetAddress()
                => Id == "u1" ? new HomeAddress { Id = "a1" } : new WorkAddress { Id = "a2" };

            [ReferenceResolver]
            public static User ResolveReference(string id) => new() { Id = id };
        }

        [InterfaceType("Address")]
        public interface IAddress
        {
            [GraphQLType<NonNullType<IdType>>]
            string Id { get; }
        }

        [ApolloKey("id")]
        public sealed class HomeAddress : IAddress
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            [ReferenceResolver]
            public static HomeAddress ResolveReference(string id) => new() { Id = id };
        }

        [ApolloKey("id")]
        public sealed class WorkAddress : IAddress
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            [ReferenceResolver]
            public static WorkAddress ResolveReference(string id) => new() { Id = id };
        }
    }

    // labels serves the non-null User.country from the id of a work address.
    public static class ApolloLabels
    {
        public sealed class Query;

        [ApolloKey("id")]
        public sealed class User
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            [ApolloExternal]
            public IAddress? Address { get; set; }

            [ApolloRequires("address { ... on WorkAddress { id } }")]
            public string GetCountry()
                => Address is WorkAddress work ? $"Country of {work.Id}" : "no work address received";

            [ReferenceResolver]
            public static User ResolveReference(string id) => new() { Id = id };
        }

        [InterfaceType("Address")]
        public interface IAddress
        {
            [GraphQLType<NonNullType<IdType>>]
            string Id { get; }
        }

        [ApolloKey("id")]
        public sealed class HomeAddress : IAddress
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            [ReferenceResolver]
            public static HomeAddress ResolveReference(string id) => new() { Id = id };
        }

        [ApolloKey("id")]
        public sealed class WorkAddress : IAddress
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            [ReferenceResolver]
            public static WorkAddress ResolveReference(string id) => new() { Id = id };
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
