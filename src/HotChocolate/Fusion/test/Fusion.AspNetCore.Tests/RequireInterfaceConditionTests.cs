using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireInterfaceConditionTests : FusionTestBase
{
    [Fact]
    public async Task Require_Should_ReadArtistName_When_ListSchemaDoesNotDefineInterfaceOfNestedCondition()
    {
        // arrange
        var calls = new ListCalls();
        using var gateway = await CreateGatewayAsync(calls, addSchemaWithInterfaces: true);

        // act
        using var response = await ExecuteAsync(gateway, "{ items { id artistLabel } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "id": "photo-1",
                    "artistLabel": "Artist: Owner of cover-photo-1"
                  },
                  {
                    "id": "video-2",
                    "artistLabel": "Artist: Owner of cover-video-2"
                  }
                ]
              }
            }
            """);
        Assert.Equal(1, calls.Items);
    }

    [Fact]
    public async Task Require_Should_ReadOwnerName_When_ListSchemaDoesNotDefineInterfaceOfFirstCondition()
    {
        // arrange
        var calls = new ListCalls();
        using var gateway = await CreateGatewayAsync(calls, addSchemaWithInterfaces: true);

        // act
        using var response = await ExecuteAsync(gateway, "{ items { id ownerLabel } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "id": "photo-1",
                    "ownerLabel": "Label: Owner of photo-1"
                  },
                  {
                    "id": "video-2",
                    "ownerLabel": "Label: Owner of video-2"
                  }
                ]
              }
            }
            """);
        Assert.Equal(1, calls.Items);
    }

    [Fact]
    public async Task Require_Should_ReadOwnerName_When_OnlyRequiringSchemaDefinesInterfaceOfCondition()
    {
        // arrange
        var calls = new ListCalls();
        using var gateway = await CreateGatewayAsync(calls, addSchemaWithInterfaces: false);

        // act
        using var response = await ExecuteAsync(gateway, "{ items { id ownerLabel } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "id": "photo-1",
                    "ownerLabel": "Label: Owner of photo-1"
                  },
                  {
                    "id": "video-2",
                    "ownerLabel": "Label: Owner of video-2"
                  }
                ]
              }
            }
            """);
        Assert.Equal(1, calls.Items);
    }

    private Task<Gateway> CreateGatewayAsync(ListCalls calls, bool addSchemaWithInterfaces)
    {
        List<(string, TestServer)> schemas =
        [
            ("a", CreateSourceSchema(
                "a",
                b => b
                    .AddQueryType<Catalog.Query>()
                    .AddType<Catalog.Photo>()
                    .AddType<Catalog.Video>(),
                configureServices: services => services.AddSingleton(calls))),
            ("b", CreateSourceSchema("b", b => b.AddQueryType<Owners.Query>())),
            ("r", CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<Labels.Query>()
                    .AddType<IHasMedia<Labels.IMedia>>()
                    .AddType<IHasArtist<Labels.Owner>>()
                    .AddType<Labels.Photo>()
                    .AddType<Labels.Video>()))
        ];

        if (addSchemaWithInterfaces)
        {
            schemas.Add(
                ("c", CreateSourceSchema(
                    "c",
                    b => b
                        .AddQueryType<Catalog.LookupQuery>()
                        .AddType<IHasMedia<Catalog.IMedia>>()
                        .AddType<IHasArtist<Catalog.Owner>>()
                        .AddType<Catalog.Photo>()
                        .AddType<Catalog.Video>())));
        }

        return CreateCompositeSchemaAsync([.. schemas], includeOperationPlan: false);
    }

    private static async Task<OperationResult> ExecuteAsync(Gateway gateway, string operation)
    {
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        using var result = await client.PostAsync(
            new OperationRequest(operation),
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        return await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
    }

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    [InterfaceType("HasMedia")]
    public interface IHasMedia<out TMedia>
    {
        TMedia? Media { get; }
    }

    [InterfaceType("HasArtist")]
    public interface IHasArtist<out TOwner>
    {
        TOwner? Artist { get; }
    }

    /// <summary>
    /// Counts the calls of the item list and reverses its order on every second call.
    /// </summary>
    public sealed class ListCalls
    {
        private int _items;

        public int Items => _items;

        public Catalog.Item[] GetItems()
        {
            Catalog.Item[] items = [new("photo-1"), new("video-2")];

            return Interlocked.Increment(ref _items) % 2 == 1 ? items : [items[1], items[0]];
        }
    }

    // a and c serve the media and the cover of each item. Only c registers the interfaces.
    public static class Catalog
    {
        public sealed class Query
        {
            public Item[] GetItems([Service] ListCalls calls) => calls.GetItems();

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [GraphQLName("Query")]
        public sealed class LookupQuery
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id) : IHasMedia<IMedia>
        {
            [Shareable]
            public IMedia? Media => Id.StartsWith("photo-", StringComparison.Ordinal) ? new Photo(Id) : new Video(Id);

            [Shareable]
            public Cover? Cover => new("cover-" + Id);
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

        public sealed record Video([property: Shareable] string Id) : IMedia
        {
            [Shareable]
            public Owner? Owner => new("owner-" + Id);
        }

        [EntityKey("id")]
        public sealed record Cover(string Id) : IHasArtist<Owner>
        {
            [Shareable]
            public Owner? Artist => new("owner-" + Id);
        }

        [EntityKey("id")]
        public sealed record Owner(string Id);
    }

    // b serves the owner of each photo and the name of each owner.
    public static class Owners
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Photo? GetPhotoById(string id) => new(id);

            [Lookup]
            [Internal]
            public Owner? GetOwnerById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Photo(string Id)
        {
            public Owner? Owner => new("owner-" + Id);
        }

        [EntityKey("id")]
        public sealed record Owner(string Id)
        {
            public string? Name => Id.Replace("owner-", "Owner of ");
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
        public sealed record Item(string Id) : IHasMedia<IMedia>
        {
            [ExternalField]
            public IMedia? Media => null;

            [ExternalField]
            public Cover? Cover => null;

            public string? GetOwnerLabel([Require("<HasMedia>.media.owner.name")] string? name)
                => $"Label: {name ?? "none"}";

            public string? GetArtistLabel([Require("cover<HasArtist>.artist.name")] string? name)
                => $"Artist: {name ?? "none"}";
        }

        [InterfaceType("Media")]
        public interface IMedia
        {
            string Id { get; }

            Owner? Owner { get; }
        }

        public sealed record Photo([property: ExternalField] string Id) : IMedia
        {
            [ExternalField]
            public Owner? Owner => null;
        }

        public sealed record Video([property: ExternalField] string Id) : IMedia
        {
            [ExternalField]
            public Owner? Owner => null;
        }

        public sealed record Cover : IHasArtist<Owner>
        {
            [ExternalField]
            public Owner? Artist => null;
        }

        public sealed record Owner([property: ExternalField] string? Name);
    }
}
