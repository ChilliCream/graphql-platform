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

public sealed class RequireLookupWithoutTargetsTests : FusionTestBase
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

    private const string CoverLabelQuery =
        """
        {
          items {
            id
            ownerLabel
            coverLabel
          }
        }
        """;

    private const string IncludeCoverQuery =
        """
        query($withCover: Boolean!) {
          items {
            id
            ownerLabel
            cover @include(if: $withCover) {
              owner {
                name
              }
            }
          }
        }
        """;

    [Fact]
    public async Task Require_Should_CallRequiringSchemaWithNull_When_NoItemHasMedia()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateCatalog(new Catalog.Data([new("i1", null), new("i2", null)])),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_CallRequiringSchemaForEachItem_When_OneItemHasNoMedia()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateCatalog(new Catalog.Data([new("i1", new Catalog.Media("m1")), new("i2", null)])),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_CallRequiringSchemaWithNull_When_TwoChainedLookupsHaveNoTargets()
    {
        // arrange
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("b", CreateSourceSchema("b", b => b.AddQueryType<ChainProvider.Query>())),
                ("c", CreateCatalog(new Catalog.Data([new("i1", null), new("i2", null)]))),
                ("d", CreateSourceSchema("d", b => b.AddQueryType<ChainOwners.Query>())),
                ("r", CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()))
            ],
            enableGlobalObjectIdentification: false);

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData("none", null)]
    [InlineData("cover-only", "m2")]
    public async Task Require_Should_CallRequiringSchema_When_MergedBatchLookupHasNoTargets(
        string name,
        string? coverId)
    {
        // arrange
        var data = new CoverCatalog.Data(
            [
                new("i1", null, null),
                new("i2", null, coverId is null ? null : new Catalog.Media(coverId))
            ]);
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateSourceSchema(
                "c",
                b => b.AddQueryType<CoverCatalog.Query>(),
                configureServices: services => services.AddSingleton(data)),
            CreateSourceSchema("r", b => b.AddQueryType<CoverLabels.Query>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(CoverLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: name);
    }

    [Theory]
    [InlineData("none", null)]
    [InlineData("cover-only", "c2")]
    public async Task Require_Should_CallRequiringSchema_When_OneOperationOfBatchHasNoTargets(
        string name,
        string? coverId)
    {
        // arrange
        var data = new TwoLookupCatalog.Data(
            [
                new("i1", null, null),
                new("i2", null, coverId is null ? null : new TwoLookupCatalog.Cover(coverId))
            ]);
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<TwoLookupProvider.Query>()),
            CreateSourceSchema(
                "c",
                b => b.AddQueryType<TwoLookupCatalog.Query>(),
                configureServices: services => services.AddSingleton(data)),
            CreateSourceSchema("r", b => b.AddQueryType<CoverLabels.Query>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(CoverLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: name);
    }

    [Fact]
    public async Task Require_Should_CallRequiringSchema_When_OtherOperationOfBatchIsSkippedByCondition()
    {
        // arrange
        var data = new TwoLookupCatalog.Data(
            [
                new("i1", null, new TwoLookupCatalog.Cover("c1")),
                new("i2", null, new TwoLookupCatalog.Cover("c2"))
            ]);
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<TwoLookupProvider.Query>()),
            CreateSourceSchema(
                "c",
                b => b.AddQueryType<TwoLookupCatalog.Query>(),
                configureServices: services => services.AddSingleton(data)),
            CreateSourceSchema("r", b => b.AddQueryType<CoverLabels.Query>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            IncludeCoverQuery,
            variables: new Dictionary<string, object?> { ["withCover"] = false });

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData("query", "i1", "Photo")]
    [InlineData("query", "i2", "Video")]
    [InlineData("mutation", "i1", "Photo")]
    [InlineData("mutation", "i2", "Video")]
    public async Task Require_Should_ReadOwnerOfEachMediaType_When_OnlyOneMediaTypeIsReturned(
        string operationKind,
        string itemId,
        string mediaType)
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<MediaProvider.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<MediaCatalog.Query>()
                    .AddMutationType<MediaCatalog.Mutation>()
                    .AddType<MediaCatalog.Photo>()
                    .AddType<MediaCatalog.Video>(),
                configureServices: services => services.AddSingleton(new MediaCatalog.Data(itemId))),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<MediaLabels.Query>()
                    .AddType<MediaLabels.Photo>()
                    .AddType<MediaLabels.Video>()));
        var document = operationKind == "query"
            ? OwnerLabelQuery
            : $$"""
                mutation {
                  createItem(id: "{{itemId}}") {
                    id
                    ownerLabel
                  }
                }
                """;

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(document);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: $"{operationKind}_{mediaType}");
    }

    [Fact]
    public async Task Require_Should_SkipRequiringField_When_NodeFieldBranchDoesNotRun()
    {
        // arrange
        using var c = CreateSourceSchema(
            "c",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Photo implements Node @key(fields: "id") {
              id: ID!
              title: String
            }

            type Video implements Node @key(fields: "id") {
              id: ID!
              owner: Owner
            }

            type Owner {
              name: String
            }
            """);
        using var r = CreateSourceSchema(
            "r",
            """
            type Query {
              videoById(id: ID!): Video @lookup @internal
            }

            type Video @key(fields: "id") {
              id: ID!
              label(name: String @require(field: "owner.name")): String
            }
            """);
        using var gateway = await CreateCompositeSchemaAsync([("c", c), ("r", r)]);

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              node(id: "UGhvdG86MQ==") {
                ... on Photo {
                  title
                }
                ... on Video {
                  label
                }
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReportOneErrorPerItem_When_LookupFails()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<FailingProvider.Query>()),
            CreateCatalog(new Catalog.Data([new("i1", new Catalog.Media("m1")), new("i2", new Catalog.Media("m2"))])),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReportOneErrorPerItem_When_LookupSchemaIsOffline()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>(), isOffline: true),
            CreateCatalog(new Catalog.Data([new("i1", new Catalog.Media("m1")), new("i2", new Catalog.Media("m2"))])),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData(
        "field",
        """
        {
          items {
            id
            ownerLabel @skip(if: true)
          }
        }
        """)]
    [InlineData(
        "parent",
        """
        {
          items @skip(if: true) {
            id
            ownerLabel
          }
        }
        """)]
    public async Task Require_Should_NotCallRequiringSchema_When_SelectionIsSkipped(string name, string document)
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateCatalog(new Catalog.Data([new("i1", null), new("i2", null)])),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(document);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: name);
    }

    [Fact]
    public async Task Requires_Should_CallRequiringSubgraphWithNull_When_NoApolloEntityHasMedia()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateApolloProvider(),
            CreateApolloCatalog(new ApolloCatalog.Data([new() { Id = "i1" }, new() { Id = "i2" }])),
            CreateApolloLabels());
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Requires_Should_CallRequiringSubgraphForEachItem_When_OneApolloEntityHasNoMedia()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateApolloProvider(),
            CreateApolloCatalog(
                new ApolloCatalog.Data(
                    [
                        new() { Id = "i1", Media = new() { Id = "m1" } },
                        new() { Id = "i2" }
                    ])),
            CreateApolloLabels());
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData("none", null)]
    [InlineData("cover-only", "c2")]
    public async Task Requires_Should_CallRequiringSubgraph_When_OneOperationOfApolloBatchHasNoTargets(
        string name,
        string? coverId)
    {
        // arrange
        var data = new ApolloCoverCatalog.Data(
            [
                new() { Id = "i1" },
                new() { Id = "i2", Cover = coverId is null ? null : new() { Id = coverId } }
            ]);
        using var gateway = await CreateApolloCoverGatewayAsync(data);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(CoverLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: name);
    }

    [Theory]
    [InlineData("none", null)]
    [InlineData("cover-only", "c2")]
    public async Task Requires_Should_CallRequiringSubgraph_When_DependencyInApolloBatchHasNoTargets(
        string name,
        string? coverId)
    {
        // arrange
        var data = new ApolloCoverCatalog.Data(
            [
                new() { Id = "i1" },
                new() { Id = "i2", Cover = coverId is null ? null : new() { Id = coverId } }
            ]);
        using var gateway = await CreateApolloCoverGatewayAsync(data);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              owners: items {
                id
                ownerLabel
              }
              covers: items {
                id
                coverLabel
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: name);
    }

    [Fact]
    public async Task Requires_Should_CallRequiringSubgraph_When_OtherApolloBatchOperationIsSkippedByCondition()
    {
        // arrange
        var data = new ApolloCoverCatalog.Data(
            [
                new() { Id = "i1", Cover = new() { Id = "c1" } },
                new() { Id = "i2", Cover = new() { Id = "c2" } }
            ]);
        using var gateway = await CreateApolloCoverGatewayAsync(data);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            IncludeCoverQuery,
            variables: new Dictionary<string, object?> { ["withCover"] = false });

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Requires_Should_NotCallRequiringSubgraph_When_ApolloLookupFails()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema(
                "b",
                b => b
                    .AddApolloFederation()
                    .AddQueryType<ApolloProvider.Query>(d => d.Name("Query"))
                    .AddType<ApolloFailingProvider.Media>()),
            CreateApolloCatalog(
                new ApolloCatalog.Data(
                    [
                        new() { Id = "i1", Media = new() { Id = "m1" } },
                        new() { Id = "i2", Media = new() { Id = "m2" } }
                    ])),
            CreateApolloLabels());
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Requires_Should_NotCallRequiringSubgraph_When_RequiringFieldIsSkipped()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateApolloProvider(),
            CreateApolloCatalog(new ApolloCatalog.Data([new() { Id = "i1" }, new() { Id = "i2" }])),
            CreateApolloLabels());
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel @skip(if: true)
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    private TestServer CreateApolloProvider()
        => CreateSourceSchema(
            "b",
            b => b
                .AddApolloFederation()
                .AddQueryType<ApolloProvider.Query>(d => d.Name("Query"))
                .AddType<ApolloProvider.Media>());

    private TestServer CreateApolloCatalog(ApolloCatalog.Data data)
        => CreateSourceSchema(
            "c",
            b => b
                .AddApolloFederation()
                .AddQueryType<ApolloCatalog.Query>(d => d.Name("Query")),
            configureServices: services => services.AddSingleton(data));

    private TestServer CreateApolloLabels()
        => CreateSourceSchema(
            "r",
            b => b
                .AddApolloFederation()
                .AddQueryType<ApolloLabels.Query>(d => d.Name("Query"))
                .AddType<ApolloLabels.Item>());

    private Task<Gateway> CreateApolloCoverGatewayAsync(ApolloCoverCatalog.Data data)
        => CreateGatewayAsync(
            CreateSourceSchema(
                "b",
                b => b
                    .AddApolloFederation()
                    .AddQueryType<ApolloProvider.Query>(d => d.Name("Query"))
                    .AddType<ApolloProvider.Media>()
                    .AddType<ApolloCoverProvider.Cover>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddApolloFederation()
                    .AddQueryType<ApolloCoverCatalog.Query>(d => d.Name("Query")),
                configureServices: services => services.AddSingleton(data)),
            CreateSourceSchema(
                "r",
                b => b
                    .AddApolloFederation()
                    .AddQueryType<ApolloLabels.Query>(d => d.Name("Query"))
                    .AddType<ApolloCoverLabels.Item>()));

    private TestServer CreateCatalog(Catalog.Data data)
        => CreateSourceSchema(
            "c",
            b => b.AddQueryType<Catalog.Query>(),
            configureServices: services => services.AddSingleton(data));

    private Task<Gateway> CreateGatewayAsync(TestServer b, TestServer c, TestServer r)
        => CreateCompositeSchemaAsync(
            [("b", b), ("c", c), ("r", r)],
            enableGlobalObjectIdentification: false);

    private static Task<GraphQLHttpResponse> PostAsync(GraphQLHttpClient client, OperationRequest request)
        => client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    // c lists the items it is given with their media.
    public static class Catalog
    {
        public sealed record Data(List<Item> Items);

        public sealed class Query
        {
            public List<Item> GetItems([Service] Data data) => data.Items;
        }

        public sealed record Item([property: Shareable] string Id, Media? Media);

        public sealed record Media([property: Shareable] string Id);
    }

    // b serves the owner of each media through an internal lookup.
    public static class Provider
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Media? GetMediaById(string id) => new(id);
        }

        public sealed record Media([property: Shareable] string Id)
        {
            public Owner? GetOwner() => new("Owner of " + Id);
        }

        public sealed record Owner(string? Name);
    }

    // Like Provider, and the media lookup fails for every media.
    public static class FailingProvider
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Provider.Media? GetMediaById(string id)
                => throw new GraphQLException("The media could not be loaded.");
        }
    }

    // b serves the owner of each media as a key only.
    public static class ChainProvider
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Media? GetMediaById(string id) => new(id);
        }

        public sealed record Media([property: Shareable] string Id)
        {
            public Owner? GetOwner() => new("o-" + Id);
        }

        [EntityKey("id")]
        public sealed record Owner(string Id);
    }

    // d serves the name of each owner.
    public static class ChainOwners
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Owner? GetOwnerById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Owner(string Id)
        {
            public string? GetName() => "Name of " + Id;
        }
    }

    // r labels each item with the owner name of its media.
    public static class Labels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        public sealed record Item([property: Shareable] string Id)
        {
            public string? GetOwnerLabel([Require("media.owner.name")] string? name)
                => $"Label: {name ?? "none"}";
        }
    }

    // c lists the items it is given with their media and cover.
    public static class CoverCatalog
    {
        public sealed record Data(List<Item> Items);

        public sealed class Query
        {
            public List<Item> GetItems([Service] Data data) => data.Items;
        }

        public sealed record Item([property: Shareable] string Id, Catalog.Media? Media, Catalog.Media? Cover);
    }

    // c lists the items it is given with their media and a cover of its own type.
    public static class TwoLookupCatalog
    {
        public sealed record Data(List<Item> Items);

        public sealed class Query
        {
            public List<Item> GetItems([Service] Data data) => data.Items;
        }

        public sealed record Item([property: Shareable] string Id, Catalog.Media? Media, Cover? Cover);

        public sealed record Cover([property: Shareable] string Id);
    }

    // b serves the owner of each media and each cover through two internal lookups.
    public static class TwoLookupProvider
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Provider.Media? GetMediaById(string id) => new(id);

            [Lookup]
            [Internal]
            public Cover? GetCoverById(string id) => new(id);
        }

        public sealed record Cover([property: Shareable] string Id)
        {
            public Provider.Owner? GetOwner() => new("Owner of " + Id);
        }
    }

    // r labels each item with the owner names of its media and its cover.
    public static class CoverLabels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        public sealed record Item([property: Shareable] string Id)
        {
            public string? GetOwnerLabel([Require("media.owner.name")] string? name)
                => $"Label: {name ?? "none"}";

            public string? GetCoverLabel([Require("cover.owner.name")] string? name)
                => $"Cover: {name ?? "none"}";
        }
    }

    // c serves i1 with the photo m1 and i2 with the video m2 owned by Ada, and lists or creates the given item.
    public static class MediaCatalog
    {
        public sealed record Data(string ItemId);

        public sealed class Query
        {
            public List<Item> GetItems([Service] Data data) => [new(data.ItemId)];

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        public sealed class Mutation
        {
            public Item CreateItem(string id) => new(id);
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

    // b serves the owner Ola of every photo.
    public static class MediaProvider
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

    // The Apollo subgraph c lists the items it is given with their media.
    public static class ApolloCatalog
    {
        public sealed record Data(List<Item> Items);

        public sealed class Query
        {
            public List<Item> GetItems([Service] Data data) => data.Items;
        }

        [GraphQLName("Item")]
        [ApolloKey("id")]
        public sealed class Item
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            public Media? Media { get; init; }

            [ReferenceResolver]
            public static Item? ResolveReference(string id, [Service] Data data)
                => data.Items.Find(item => item.Id == id);
        }

        [GraphQLName("Media")]
        [ApolloKey("id")]
        public sealed class Media
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            [ReferenceResolver]
            public static Media ResolveReference(string id) => new() { Id = id };
        }
    }

    // The Apollo subgraph b serves the owner of each media.
    public static class ApolloProvider
    {
        public sealed class Query;

        [GraphQLName("Media")]
        [ApolloKey("id")]
        public sealed class Media
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            public Owner? GetOwner() => new() { Name = "Owner of " + Id };

            [ReferenceResolver]
            public static Media ResolveReference(string id) => new() { Id = id };
        }

        [GraphQLName("Owner")]
        [ApolloShareable]
        public sealed class Owner
        {
            public string? Name { get; init; }
        }
    }

    // The Apollo subgraph r labels each item with the owner name of its media.
    public static class ApolloLabels
    {
        public sealed class Query;

        [GraphQLName("Item")]
        [ApolloKey("id")]
        public sealed class Item
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            [ApolloExternal]
            public Media? Media { get; set; }

            [ApolloRequires("media { owner { name } }")]
            public string GetOwnerLabel() => $"Label: {Media?.Owner?.Name ?? "none"}";

            [ReferenceResolver]
            public static Item ResolveReference(string id) => new() { Id = id };
        }

        [GraphQLName("Media")]
        [ApolloKey("id", resolvable: false)]
        public sealed class Media
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            [ApolloExternal]
            public Owner? Owner { get; set; }
        }

        [GraphQLName("Owner")]
        [ApolloShareable]
        public sealed class Owner
        {
            [ApolloExternal]
            public string? Name { get; set; }
        }
    }

    // Like ApolloProvider, and the media lookup fails for every media.
    public static class ApolloFailingProvider
    {
        [GraphQLName("Media")]
        [ApolloKey("id")]
        public sealed class Media
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            public ApolloProvider.Owner? GetOwner() => new() { Name = "Owner of " + Id };

            [ReferenceResolver]
            public static Media ResolveReference(string id)
                => throw new GraphQLException("The media could not be loaded.");
        }
    }

    // The Apollo subgraph c lists the items it is given with their media and a cover of its own type.
    public static class ApolloCoverCatalog
    {
        public sealed record Data(List<Item> Items);

        public sealed class Query
        {
            public List<Item> GetItems([Service] Data data) => data.Items;
        }

        [GraphQLName("Item")]
        [ApolloKey("id")]
        public sealed class Item
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            public ApolloCatalog.Media? Media { get; init; }

            public Cover? Cover { get; init; }

            [ReferenceResolver]
            public static Item? ResolveReference(string id, [Service] Data data)
                => data.Items.Find(item => item.Id == id);
        }

        [GraphQLName("Cover")]
        [ApolloKey("id")]
        public sealed class Cover
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            [ReferenceResolver]
            public static Cover ResolveReference(string id) => new() { Id = id };
        }
    }

    // The Apollo subgraph b serves the owner of each cover next to the owner of each media.
    public static class ApolloCoverProvider
    {
        [GraphQLName("Cover")]
        [ApolloKey("id")]
        public sealed class Cover
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            public ApolloProvider.Owner? GetOwner() => new() { Name = "Owner of " + Id };

            [ReferenceResolver]
            public static Cover ResolveReference(string id) => new() { Id = id };
        }
    }

    // The Apollo subgraph r labels each item with the owner names of its media and its cover.
    public static class ApolloCoverLabels
    {
        [GraphQLName("Item")]
        [ApolloKey("id")]
        public sealed class Item
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            [ApolloExternal]
            public ApolloLabels.Media? Media { get; set; }

            [ApolloExternal]
            public Cover? Cover { get; set; }

            [ApolloRequires("media { owner { name } }")]
            public string GetOwnerLabel() => $"Label: {Media?.Owner?.Name ?? "none"}";

            [ApolloRequires("cover { owner { name } }")]
            public string GetCoverLabel() => $"Cover: {Cover?.Owner?.Name ?? "none"}";

            [ReferenceResolver]
            public static Item ResolveReference(string id) => new() { Id = id };
        }

        [GraphQLName("Cover")]
        [ApolloKey("id", resolvable: false)]
        public sealed class Cover
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            [ApolloExternal]
            public ApolloLabels.Owner? Owner { get; set; }
        }
    }

    // r labels each item with the owner name of its photo or video.
    public static class MediaLabels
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
