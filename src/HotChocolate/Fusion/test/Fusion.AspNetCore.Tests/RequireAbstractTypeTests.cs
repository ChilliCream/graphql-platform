using System.Net;
using System.Reflection;
using HotChocolate.ApolloFederation.Resolvers;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ApolloExternalAttribute = HotChocolate.ApolloFederation.Types.ExternalAttribute;
using ApolloKeyAttribute = HotChocolate.ApolloFederation.Types.KeyAttribute;
using ApolloRequiresAttribute = HotChocolate.ApolloFederation.Types.RequiresAttribute;

namespace HotChocolate.Fusion;

public sealed class RequireAbstractTypeTests : FusionTestBase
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

    [Fact]
    public async Task Require_Should_ReadEachOwner_When_InterfaceFieldIsExternalForType()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<Catalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));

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
    public async Task Require_Should_WithholdOnlyPhotoItem_When_PhotoLookupReturnsNoEntity()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<ProviderWithoutPhoto.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<Catalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema("r", b => b.AddQueryType<NullableLabels.Query>()));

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
    public async Task Require_Should_WithholdOnlyPhotoItem_When_PhotoLookupFails()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "b",
                b => b.AddQueryType<ProviderWithoutPhoto.FailingQuery>(d => d.Name("Query"))),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<Catalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema("r", b => b.AddQueryType<NullableLabels.Query>()));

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
    public async Task Require_Should_WithholdOnlyPhotoItem_When_PhotoSchemaIsOffline()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>(), isOffline: true),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<Catalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema("r", b => b.AddQueryType<NullableLabels.Query>()));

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
    public async Task Require_Should_WithholdOnlyPhotoItem_When_PhotoSchemaAnswersInternalServerError()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "b",
                b => b.AddQueryType<Provider.Query>(),
                mockHttpResponse: _ => Task.FromResult(
                    new HttpResponseMessage(HttpStatusCode.InternalServerError))),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<Catalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema("r", b => b.AddQueryType<NullableLabels.Query>()));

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
    public async Task Require_Should_ReturnTitleOfEachItem_When_ApolloSchemaRequiresOwnerOfMissingPhoto()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<ProviderWithoutPhoto.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<Catalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddApolloFederation()
                    .AddQueryType(d => d.Name("Query"))
                    .AddType<ApolloLabels.Item>()
                    .AddType<ApolloLabels.Photo>()
                    .AddType<ApolloLabels.Video>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel
                title
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        var titles = response.Data
            .GetProperty("items")
            .EnumerateArray()
            .Select(item => item.GetProperty("title").GetString());
        Assert.Equal(["Title of i1", "Title of i2"], titles);
    }

    [Fact]
    public async Task Require_Should_ReadEachOwner_When_ExternalFieldIsRequiredInSameSchema()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<ProviderWithItemPhoto.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<CatalogWithPhotoOwner.Query>()
                    .AddType<CatalogWithPhotoOwner.Photo>()
                    .AddType<CatalogWithPhotoOwner.Video>()),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));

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
    public async Task Require_Should_FetchListOnce_When_RequiringFieldIsDeferredAndListChangesOrder()
    {
        // arrange
        var counter = new CatalogMutation.CallCounter();
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<RotatingVideoCatalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<RotatingVideoCatalog.Video>(),
                configureServices: services => services.AddSingleton(counter)),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ... @defer {
                  ownerLabel
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
        Assert.Equal(1, counter.Calls);
    }

    [Fact]
    public async Task Require_Should_ReadEachOwner_When_RequirementSelectsEachUnionMember()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<UnionCatalog.Query>()
                    .AddType<UnionCatalog.Photo>()
                    .AddType<UnionCatalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<UnionLabels.Query>()
                    .AddType<UnionLabels.Photo>()
                    .AddType<UnionLabels.Video>()));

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
    public async Task Require_Should_ReadPhotoOwner_When_RequirementHasTypeCondition()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<Catalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<TypedLabels.Query>()
                    .AddType<TypedLabels.Photo>()));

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
    public async Task Require_Should_ReadEachOwner_When_OwnerNameIsServedByOtherSchemaOnly()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<CatalogWithoutOwnerName.Query>()
                    .AddType<CatalogWithoutOwnerName.Photo>()
                    .AddType<CatalogWithoutOwnerName.Video>()),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));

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
    public async Task Require_Should_ReadEachOwner_When_RequirementPassesListOfInterface()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<ListCatalog.Query>()
                    .AddType<ListCatalog.Photo>()
                    .AddType<ListCatalog.Video>()),
            CreateSourceSchema("r", b => b.AddQueryType<ListLabels.Query>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabels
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
    public async Task Require_Should_ReadEachOwner_When_RequirementPassesTwoInterfaceFields()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "b",
                b => b
                    .AddQueryType<PartyProvider.Query>()
                    .AddType<PartyProvider.Company>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<PartyCatalog.Query>()
                    .AddType<PartyCatalog.Photo>()
                    .AddType<PartyCatalog.Video>()
                    .AddType<PartyCatalog.Person>()
                    .AddType<PartyCatalog.Company>()),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));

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
    public async Task Require_Should_CreateItemOnce_When_MutationFieldHasRequirementThroughInterface()
    {
        // arrange
        var counter = new CatalogMutation.CallCounter();
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<Catalog.Query>()
                    .AddMutationType<CatalogMutation.Mutation>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>(),
                configureServices: services => services.AddSingleton(counter)),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            mutation {
              createItem {
                id
                ownerLabel
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, counter.Calls);
    }

    [Theory]
    [InlineData("i1", "Photo", true)]
    [InlineData("i2", "Video", true)]
    [InlineData("i1", "Photo", false)]
    [InlineData("i2", "Video", false)]
    public async Task Require_Should_ReadOwnerOfMedia_When_ItemListHoldsOneMediaType(
        string itemId,
        string mediaType,
        bool hasItemLookup)
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateSingleItemCatalog(hasItemLookup, new CatalogMutation.CallCounter()),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            $$"""
            {
              items(id: "{{itemId}}") {
                id
                ownerLabel
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(
            gateway,
            request,
            result,
            postFix: GetSingleItemPostFix(mediaType, hasItemLookup));
    }

    [Theory]
    [InlineData("i1", "Photo", true)]
    [InlineData("i2", "Video", true)]
    [InlineData("i1", "Photo", false)]
    [InlineData("i2", "Video", false)]
    public async Task Require_Should_ReadOwnerOfMedia_When_MutationFieldCreatesOneMediaType(
        string itemId,
        string mediaType,
        bool hasItemLookup)
    {
        // arrange
        var counter = new CatalogMutation.CallCounter();
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateSingleItemCatalog(hasItemLookup, counter),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            $$"""
            mutation {
              createItem(id: "{{itemId}}") {
                id
                ownerLabel
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(
            gateway,
            request,
            result,
            postFix: GetSingleItemPostFix(mediaType, hasItemLookup));
        Assert.Equal(1, counter.Calls);
    }

    private TestServer CreateSingleItemCatalog(bool hasItemLookup, CatalogMutation.CallCounter counter)
        => CreateSourceSchema(
            "c",
            b =>
            {
                if (hasItemLookup)
                {
                    b.AddQueryType<SingleItemCatalog.QueryWithItemLookup>(d => d.Name("Query"));
                }
                else
                {
                    b.AddQueryType<SingleItemCatalog.Query>();
                }

                b.AddMutationType<SingleItemCatalog.Mutation>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>();
            },
            configureServices: services => services.AddSingleton(counter));

    private static string GetSingleItemPostFix(string mediaType, bool hasItemLookup)
        => hasItemLookup ? $"{mediaType}_WithItemLookup" : $"{mediaType}_WithoutItemLookup";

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

    // c lists i1 with the photo m1 and i2 with the video m2, and serves the owner Ada of m2.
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

    // c lists i1 with the video of Ola and i2 with the video of Ada, in another order on every call.
    public static class RotatingVideoCatalog
    {
        public sealed class Query
        {
            public List<Item> GetItems([Service] CatalogMutation.CallCounter counter)
            {
                counter.Increment();
                return counter.Calls % 2 == 1
                    ? [new("i1"), new("i2")]
                    : [new("i2"), new("i1")];
            }

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public Catalog.IMedia? GetMedia() => new Video(Id == "i1" ? "m1" : "m2");
        }

        public sealed record Video(string Id) : Catalog.IMedia
        {
            public Catalog.Owner? Owner => Id == "m1" ? new("o1", "Ola") : new("o2", "Ada");
        }
    }

    // c creates the item i1 with the photo m1 and counts the calls of createItem.
    public static class CatalogMutation
    {
        public sealed class Mutation
        {
            public Catalog.Item CreateItem([Service] CallCounter counter)
            {
                counter.Increment();
                return new Catalog.Item("i1");
            }
        }

        public sealed class CallCounter
        {
            private int _calls;

            public int Calls => _calls;

            public void Increment() => Interlocked.Increment(ref _calls);
        }
    }

    // Like Catalog, with items(id) listing only the item with that id and createItem(id) creating it.
    public static class SingleItemCatalog
    {
        public sealed class Query
        {
            public List<Catalog.Item> GetItems(string id) => [new(id)];
        }

        public sealed class QueryWithItemLookup
        {
            public List<Catalog.Item> GetItems(string id) => [new(id)];

            [Lookup]
            [Internal]
            public Catalog.Item? GetItemById(string id) => new(id);
        }

        public sealed class Mutation
        {
            public Catalog.Item CreateItem(string id, [Service] CatalogMutation.CallCounter counter)
            {
                counter.Increment();
                return new Catalog.Item(id);
            }
        }
    }

    // Like Catalog, and Item.photoOwner keeps Photo.owner as an external field of c.
    public static class CatalogWithPhotoOwner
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

            [ExternalField]
            public Photo? Photo => null;

            public string GetPhotoOwner([Require("photo.owner.name")] string? name)
                => name is null ? "no owner name received" : $"Owner {name}";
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

    // Like Catalog, but c does not serve Owner.name.
    public static class CatalogWithoutOwnerName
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
            public Owner? Owner => new("o2");
        }

        [EntityKey("id")]
        public sealed record Owner(string Id);
    }

    // c lists i1 with the media m1 and m2, and i2 with the media m2.
    public static class ListCatalog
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
            public List<IMedia> GetMedias()
                => Id == "i1" ? [new Photo("m1"), new Video("m2")] : [new Video("m2")];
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

    // Like Catalog, with Media as a union.
    public static class UnionCatalog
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

        [UnionType("Media")]
        public interface IMedia;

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

    // c lists i1 with the photo m1 (owner from b), i2 with the video m2 owned by the company
    // k2 (name from b) and i3 with the video m3 owned by the person Pia.
    public static class PartyCatalog
    {
        public sealed class Query
        {
            public List<Item> GetItems() => [new("i1"), new("i2"), new("i3")];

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
                    "i2" => new Video("m2"),
                    _ => new Video("m3")
                };
        }

        [InterfaceType("Media")]
        public interface IMedia
        {
            string Id { get; }

            IParty? Owner { get; }
        }

        [EntityKey("id")]
        public sealed record Photo(string Id) : IMedia
        {
            [ExternalField]
            public IParty? Owner => null;
        }

        public sealed record Video(string Id) : IMedia
        {
            public IParty? Owner => Id == "m2" ? new Company("k2") : new Person("p1", "Pia");
        }

        [InterfaceType("Party")]
        public interface IParty
        {
            string Id { get; }

            string? Name { get; }
        }

        public sealed record Person(string Id, string? Name) : IParty;

        [EntityKey("id")]
        public sealed record Company(string Id) : IParty
        {
            [ExternalField]
            public string? Name => null;
        }
    }

    // b serves the owner Ola of the photo m1 and the names of all owners.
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

    // Like Provider, but the lookup of b delivers no photo.
    public static class ProviderWithoutPhoto
    {
        public sealed class Query
        {
            [Lookup]
            public Provider.Photo? GetPhotoById(string id) => null;

            [Lookup]
            public Provider.Owner? GetOwnerById(string id) => new(id, id == "o1" ? "Ola" : "Ada");
        }

        public sealed class FailingQuery
        {
            [Lookup]
            public Provider.Photo? GetPhotoById(string id)
                => throw new GraphQLException("The photo could not be loaded.");

            [Lookup]
            public Provider.Owner? GetOwnerById(string id) => new(id, id == "o1" ? "Ola" : "Ada");
        }
    }

    // Like Provider, and b also serves Item.photo.
    public static class ProviderWithItemPhoto
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);

            [Lookup]
            public Photo? GetPhotoById(string id) => new(id);

            [Lookup]
            public Owner? GetOwnerById(string id) => new(id, id == "o1" ? "Ola" : "Ada");
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public Photo? Photo => Id == "i1" ? new("m1") : null;
        }

        [EntityKey("id")]
        public sealed record Photo(string Id)
        {
            public Owner? Owner => new("o1", "Ola");
        }

        [EntityKey("id")]
        public sealed record Owner(string Id, [property: Shareable] string? Name);
    }

    // b serves the company k1 Kite as the owner of the photo m1 and the names of all companies.
    public static class PartyProvider
    {
        public sealed class Query
        {
            [Lookup]
            public Photo? GetPhotoById(string id) => new(id);

            [Lookup]
            public Company? GetCompanyById(string id) => new(id, id == "k1" ? "Kite" : "Kestrel");
        }

        [EntityKey("id")]
        public sealed record Photo(string Id)
        {
            public IParty? Owner => new Company("k1", "Kite");
        }

        [InterfaceType("Party")]
        public interface IParty
        {
            string Id { get; }

            string? Name { get; }
        }

        [EntityKey("id")]
        public sealed record Company(string Id, string? Name) : IParty;
    }

    public static class Labels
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
            public string GetOwnerLabel([Require("media.owner.name")] string? name)
                => name is null ? "no owner name received" : $"Owner {name}";
        }
    }

    // Like Labels, but a missing label does not remove the item.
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
            public string? GetOwnerLabel([Require("media.owner.name")] string? name)
                => name is null ? "no owner name received" : $"Owner {name}";
        }
    }

    // The Apollo Federation variant of Labels, which also serves the title of each item.
    public static class ApolloLabels
    {
        [ApolloKey("id")]
        public sealed record Item(string Id, [property: GraphQLIgnore] string? OwnerName)
        {
            [ApolloExternal]
            public IMedia? Media => null;

            public string? GetTitle() => $"Title of {Id}";

            [ApolloRequires("media { owner { name } }")]
            public string? GetOwnerLabel()
                => OwnerName is null ? "no owner name received" : $"Owner {OwnerName}";

            [ReferenceResolver]
            public static Item ResolveReference(string id, [Map("media.owner.name")] string? ownerName)
                => new(id, ownerName);
        }

        [InterfaceType("Media")]
        public interface IMedia
        {
            [GraphQLType<ObjectType<Owner>>]
            Owner? Owner { get; }
        }

        public sealed record Photo : IMedia
        {
            [ApolloExternal]
            [GraphQLType<ObjectType<Owner>>]
            public Owner? Owner => null;
        }

        public sealed record Video : IMedia
        {
            [ApolloExternal]
            [GraphQLType<ObjectType<Owner>>]
            public Owner? Owner => null;
        }

        public sealed record Owner
        {
            [ApolloExternal]
            [GraphQLType<StringType>]
            public string? Name => null;
        }
    }

    public static class ListLabels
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
            public string GetOwnerLabels([Require("medias[owner.name]")] List<string?>? names)
                => names is null
                    ? "no owner names received"
                    : $"Owners {string.Join(", ", names.Select(name => name ?? "unknown"))}";
        }
    }

    public static class TypedLabels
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

    public static class UnionLabels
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

            public string GetOwnerLabel(
                [Require("media<Photo>.owner.name | media<Video>.owner.name")] string? name)
                => name is null ? "no owner name received" : $"Owner {name}";
        }

        [UnionType("Media")]
        public interface IMedia;

        public sealed record Photo : IMedia
        {
            [ExternalField]
            [GraphQLType<ObjectType<Owner>>]
            public Owner? Owner => null;
        }

        public sealed record Video : IMedia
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
