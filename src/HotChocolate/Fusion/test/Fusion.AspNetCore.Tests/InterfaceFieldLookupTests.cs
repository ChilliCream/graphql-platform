using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class InterfaceFieldLookupTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_ReturnOwnerOfEachMedia_When_OneTypeNeedsTwoLookups()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                media {
                  owner {
                    name
                  }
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
    public async Task Execute_Should_ReturnOwnerOfEachMedia_When_FragmentSelectsTypeThatNeedsTwoLookups()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                media {
                  owner {
                    name
                  }
                  ... on Audio {
                    id
                  }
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
    public async Task Execute_Should_ReturnOwnerOfEachMedia_When_ItemsAreDeferred()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              __typename
              ... @defer {
                items {
                  id
                  media {
                    owner {
                      name
                    }
                  }
                }
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
    }

    private Task<Gateway> CreateGatewayAsync()
    {
        var b = CreateSourceSchema("b", b => b.AddQueryType<Photos.Query>());
        var c = CreateSourceSchema(
            "c",
            b => b
                .AddQueryType<Catalog.Query>()
                .AddType<Catalog.Photo>()
                .AddType<Catalog.Audio>()
                .AddType<Catalog.Video>(),
            configureServices: services => services.AddSingleton<Catalog.Data>());
        var d = CreateSourceSchema("d", b => b.AddQueryType<Audios.Query>());
        var e = CreateSourceSchema("e", b => b.AddQueryType<Names.Query>());

        return CreateCompositeSchemaAsync(
            [("b", b), ("c", c), ("d", d), ("e", e)],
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

    // c lists i1 with a photo, i2 with an audio and i3 with a video, starts the list one item later on every
    // call, and serves the owner of a video.
    public static class Catalog
    {
        public sealed class Data
        {
            private static readonly Item[] s_items =
            [
                new("i1", new Photo("photo-1")),
                new("i2", new Audio("audio-2")),
                new("i3", new Video("video-3"))
            ];

            private int _calls;

            public Item[] GetItems()
            {
                var start = (Interlocked.Increment(ref _calls) - 1) % s_items.Length;

                return [.. s_items[start..], .. s_items[..start]];
            }
        }

        public sealed class Query
        {
            public Item[] GetItems([Service] Data data) => data.GetItems();
        }

        public sealed record Item(string Id, IMedia? Media);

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
    }

    // b serves the owner of each photo.
    public static class Photos
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Photo? GetPhotoById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Photo(string Id)
        {
            public Catalog.Owner? GetOwner() => new("owner-" + Id, "Owner of " + Id);
        }
    }

    // d serves the owner of each audio as a key only.
    public static class Audios
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Audio? GetAudioById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Audio(string Id)
        {
            public Owner? GetOwner() => new("owner-" + Id);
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
}
