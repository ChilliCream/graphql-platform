using System.Net;
using System.Reflection;
using HotChocolate.ApolloFederation.Resolvers;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;
using ApolloKeyAttribute = HotChocolate.ApolloFederation.Types.KeyAttribute;
using ApolloShareableAttribute = HotChocolate.ApolloFederation.Types.ShareableAttribute;

namespace HotChocolate.Fusion;

public sealed class RequirePartialProviderTests : FusionTestBase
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
    public async Task Require_Should_LabelItemsOfOtherProviders_When_ProviderOfOneTypeIsOffline()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(["photo-1", "video-2"], offline: ["b"]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_LabelItemsOfOtherProviders_When_ProviderOfOneTypeAnswersInternalServerError()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            ["photo-1", "video-2"],
            offline: [],
            photoResponse: _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_LabelItemsOfRemainingProvider_When_TwoOfThreeProvidersAreOffline()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(["photo-1", "audio-2", "video-3"], offline: ["b", "d"]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_LabelOnlyItemWithNullOwner_When_EveryProviderIsOffline()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(["photo-1", "audio-2", "ownerless-3"], offline: ["b", "d"]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_LabelItemsOfOtherProviders_When_SecondLookupOfChainIsOffline()
    {
        // arrange
        // d serves the owner of an audio as a key and e serves its name
        using var gateway = await CreateGatewayAsync(["audio-1", "photo-2", "video-3"], offline: ["e"]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_LabelItemsOfOtherProviders_When_RequiringSchemaRunsBatch()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(["photo-1", "video-2"], offline: ["b"]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel
                coverLabel
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_LabelOwners_When_OnlyProviderOfCoverLabelIsOffline()
    {
        // arrange
        // d is one of the providers of the owner label and the only provider of the cover label
        using var gateway = await CreateGatewayAsync(["photo-1", "video-2"], offline: ["d"]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel
                coverLabel
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_LabelItemsOfOtherProviders_When_ClientSelectsObjectOfOtherRequirement()
    {
        // arrange
        // the cover label reads the cover, and b delivers nothing for it
        using var gateway = await CreateGatewayAsync(
            ["photo-1", "video-2"],
            offline: ["b"],
            useItemLookup: true);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel
                coverLabel
                cover {
                  id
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
    public async Task Require_Should_LabelItemsOfOtherProviders_When_OfflineProviderAlsoServesPriceOfItem()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(["photo-1", "video-2"], offline: ["b"]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel
                price
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_LabelItemsOfOtherProviders_When_MutationReturnsItems()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(["photo-1", "video-2"], offline: ["b"]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            mutation {
              createItems {
                id
                ownerLabel
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_LabelItemsOfOtherProviders_When_ApolloProviderIsOffline()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(["photo-1", "video-2"], offline: ["b"], useApolloPhotos: true);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_LabelItemsOfOtherProviders_When_OfflineApolloProviderRunsBatch()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(["photo-1", "video-2"], offline: ["b"], useApolloPhotos: true);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel
                price
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    private Task<Gateway> CreateGatewayAsync(
        string[] medias,
        string[] offline,
        Func<HttpRequestMessage, Task<HttpResponseMessage>>? photoResponse = null,
        bool useApolloPhotos = false,
        bool useItemLookup = false)
    {
        var b = CreateSourceSchema(
            "b",
            x =>
            {
                if (useApolloPhotos)
                {
                    x.AddApolloFederation()
                        .AddQueryType<ApolloPhotos.Query>()
                        .AddType<ApolloPhotos.Item>()
                        .AddType<ApolloPhotos.Photo>();
                }
                else
                {
                    x.AddQueryType<Photos.Query>();
                }
            },
            isOffline: offline.Contains("b"),
            mockHttpResponse: photoResponse);
        var c = CreateSourceSchema(
            "c",
            x =>
            {
                x.AddQueryType<Catalog.Query>()
                    .AddMutationType<Catalog.Mutation>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Audio>()
                    .AddType<Catalog.Video>();

                if (useItemLookup)
                {
                    x.AddTypeExtension<Catalog.ItemLookup>();
                }
            },
            configureServices: services => services.AddSingleton(new Catalog.Data(medias)));
        var d = CreateSourceSchema(
            "d",
            x => x.AddQueryType<Audios.Query>(),
            isOffline: offline.Contains("d"));
        var e = CreateSourceSchema(
            "e",
            x => x.AddQueryType<Names.Query>(),
            isOffline: offline.Contains("e"));
        var r = CreateSourceSchema(
            "r",
            x => x
                .AddQueryType<Labels.Query>()
                .AddType<Labels.Photo>()
                .AddType<Labels.Audio>()
                .AddType<Labels.Video>());

        return CreateCompositeSchemaAsync(
            [("b", b), ("c", c), ("d", d), ("e", e), ("r", r)],
            enableGlobalObjectIdentification: false);
    }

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

    // c lists one item for each media id, in reverse order on every second call, and serves the owner of a video.
    // An "ownerless" media is a video without owner.
    public static class Catalog
    {
        public sealed class Data(string[] medias)
        {
            private readonly Item[] _items = [.. medias.Select((media, index) => new Item($"i{index + 1}", media))];
            private int _calls;

            public Item[] GetItems()
                => Interlocked.Increment(ref _calls) % 2 == 0 ? [.. _items.Reverse()] : _items;

            public Item? GetItemById(string id) => _items.FirstOrDefault(t => t.Id == id);
        }

        public sealed class Query
        {
            public Item[] GetItems([Service] Data data) => data.GetItems();
        }

        [ExtendObjectType<Query>]
        public sealed class ItemLookup
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id, [Service] Data data) => data.GetItemById(id);
        }

        public sealed class Mutation
        {
            public Item[] CreateItems([Service] Data data) => data.GetItems();
        }

        [EntityKey("id")]
        public sealed record Item([property: Shareable] string Id, [property: GraphQLIgnore] string MediaId)
        {
            public IMedia? GetMedia()
                => MediaId.Split('-')[0] switch
                {
                    "photo" => new Photo(MediaId),
                    "audio" => new Audio(MediaId),
                    _ => new Video(MediaId)
                };

            public Cover GetCover() => new("cover-" + Id);
        }

        [UnionType("Media")]
        public interface IMedia;

        [EntityKey("id")]
        public sealed record Photo(string Id) : IMedia;

        [EntityKey("id")]
        public sealed record Audio(string Id) : IMedia;

        public sealed record Video(string Id) : IMedia
        {
            public Owner? GetOwner()
                => Id.StartsWith("ownerless") ? null : new Owner("owner-" + Id, "Owner of " + Id);
        }

        [EntityKey("id")]
        public sealed record Owner(string Id, [property: Shareable] string? Name);

        [EntityKey("id")]
        public sealed record Cover(string Id);
    }

    // b serves the owner of each photo and the price of each item.
    public static class Photos
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Photo? GetPhotoById(string id) => new(id);

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item([property: Shareable] string Id)
        {
            public int? GetPrice() => 10;
        }

        [EntityKey("id")]
        public sealed record Photo(string Id)
        {
            public Catalog.Owner? GetOwner() => new("owner-" + Id, "Owner of " + Id);
        }
    }

    // The Apollo Federation variant of b.
    public static class ApolloPhotos
    {
        public sealed class Query
        {
            public string GetPing() => "pong";
        }

        [ApolloKey("id")]
        public sealed record Item([property: ApolloShareable] string Id)
        {
            public int? GetPrice() => 10;

            [ReferenceResolver]
            public static Item ResolveReference(string id) => new(id);
        }

        [ApolloKey("id")]
        public sealed record Photo(string Id)
        {
            public Owner? GetOwner() => new("owner-" + Id, "Owner of " + Id);

            [ReferenceResolver]
            public static Photo ResolveReference(string id) => new(id);
        }

        [ApolloShareable]
        public sealed record Owner(string Id, string? Name);
    }

    // d serves the owner of each audio and the artist of each cover as a key only.
    public static class Audios
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Audio? GetAudioById(string id) => new(id);

            [Lookup]
            [Internal]
            public Cover? GetCoverById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Audio(string Id)
        {
            public Owner? GetOwner() => new("owner-" + Id);
        }

        [EntityKey("id")]
        public sealed record Cover(string Id)
        {
            public Owner? GetArtist() => new("owner-" + Id);
        }

        [EntityKey("id")]
        public sealed record Owner(string Id);
    }

    // e serves the name of each owner.
    public static class Names
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Catalog.Owner? GetOwnerById(string id) => new(id, id.Replace("owner-", "Owner of "));
        }
    }

    // r labels each item with the name of the owner of its media and with the name of the artist of its cover.
    public static class Labels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item([property: Shareable] string Id)
        {
            [ExternalField]
            public IMedia? GetMedia() => null;

            public string? GetOwnerLabel(
                [Require("media<Photo>.owner.name | media<Audio>.owner.name | media<Video>.owner.name")] string? name)
                => $"Label: {name ?? "none"}";

            public string? GetCoverLabel([Require("cover.artist.name")] string? name) => $"Cover: {name ?? "none"}";
        }

        [UnionType("Media")]
        public interface IMedia;

        public sealed record Photo : IMedia
        {
            [ExternalField]
            [GraphQLType<ObjectType<Owner>>]
            public Owner? Owner => null;
        }

        public sealed record Audio : IMedia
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
