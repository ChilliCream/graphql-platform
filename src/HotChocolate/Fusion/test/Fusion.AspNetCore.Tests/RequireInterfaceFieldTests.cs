using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireInterfaceFieldTests : FusionTestBase
{
    [Fact]
    public async Task Require_Should_LabelEachItem_When_OneTypeNeedsTwoLookups()
    {
        // arrange
        using var gateway = await CreateGatewayAsync("photo-1", "audio-2", "video-3");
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
    public async Task Require_Should_LabelEachVideo_When_TitleIsDeferred()
    {
        // arrange
        using var gateway = await CreateGatewayAsync("video-1", "video-2");
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                w: ownerStamp
                ... @defer {
                  title
                }
                ownerStamp
                price
                twin {
                  cover {
                    id
                  }
                  coverLabel
                  coverStamp
                }
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
    }

    private Task<Gateway> CreateGatewayAsync(params string[] medias)
    {
        var b = CreateSourceSchema("b", b => b.AddQueryType<Photos.Query>());
        var c = CreateSourceSchema(
            "c",
            b => b
                .AddQueryType<Catalog.Query>()
                .AddType<Catalog.Photo>()
                .AddType<Catalog.Audio>()
                .AddType<Catalog.Video>(),
            configureServices: services => services.AddSingleton(new Catalog.Data(medias)));
        var d = CreateSourceSchema("d", b => b.AddQueryType<Audios.Query>());
        var e = CreateSourceSchema("e", b => b.AddQueryType<Names.Query>());
        var r = CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>());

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

    // c lists one item for each media id, starts the list one item later on every call, and serves the owner
    // of a video. The twin of an item is the item at the other end of the list.
    public static class Catalog
    {
        public sealed class Data(string[] medias)
        {
            private readonly Item[] _items = [.. medias.Select((media, index) => new Item($"i{index + 1}", media))];
            private int _calls;

            public Item[] GetItems()
            {
                var start = (Interlocked.Increment(ref _calls) - 1) % _items.Length;

                return [.. _items[start..], .. _items[..start]];
            }

            public Item? GetItemById(string id) => _items.FirstOrDefault(t => t.Id == id);

            public Item GetTwin(Item item) => _items[_items.Length - 1 - Array.IndexOf(_items, item)];
        }

        public sealed class Query
        {
            public Item[] GetItems([Service] Data data) => data.GetItems();

            [Lookup]
            [Internal]
            public Item? GetItemById(string id, [Service] Data data) => data.GetItemById(id);
        }

        [EntityKey("id")]
        public sealed record Item([property: Shareable] string Id, [property: GraphQLIgnore] string MediaId)
        {
            [Shareable]
            public string GetTitle() => "Title of " + Id;

            public IMedia? GetMedia()
                => MediaId.Split('-')[0] switch
                {
                    "photo" => new Photo(MediaId),
                    "audio" => new Audio(MediaId),
                    _ => new Video(MediaId)
                };

            public Cover GetCover() => new("cover-" + Id);

            public Item GetTwin([Service] Data data) => data.GetTwin(this);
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

        [EntityKey("id")]
        public sealed record Audio(string Id) : IMedia
        {
            [ExternalField]
            public Owner? Owner => null;
        }

        public sealed record Video(string Id) : IMedia
        {
            public Owner? Owner => new("owner-" + Id, "Owner of " + Id);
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
            [Shareable]
            public string GetTitle() => "Title of " + Id;

            public string? GetOwnerLabel([Require("media.owner.name")] string? name) => $"Label: {name ?? "none"}";

            public string GetOwnerStamp([Require("media.owner.name")] string? name) => $"Stamp: {name ?? "none"}";

            public string? GetCoverLabel([Require("cover.artist.name")] string? name) => $"Cover: {name ?? "none"}";

            public string GetCoverStamp([Require("cover.artist.name")] string? name)
                => $"CoverStamp: {name ?? "none"}";
        }
    }
}
