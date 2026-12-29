using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireExternalSourceTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_ReturnOwners_When_UnusedSchemaRequiresTheSamePathBelowAUnion()
    {
        // arrange
        var items = new Catalog.ItemList();
        using var gateway = await CreateCompositeSchemaAsync(
            [
                .. CreateDataSchemas(items),
                ("r", CreateSourceSchema(
                    "r",
                    b => b.AddQueryType<Labels.Query>().AddType<Labels.Photo>().AddType<Labels.Video>()))
            ],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                media {
                  ... on Photo {
                    owner {
                      name
                    }
                  }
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
        Assert.Equal(1, items.Calls);
    }

    [Fact]
    public async Task Execute_Should_ReturnOwners_When_UnusedSchemaRequiresTheSamePathBelowAnInterface()
    {
        // arrange
        var items = new CatalogInterface.ItemList();
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("b", CreateSourceSchema("b", b => b.AddQueryType<Photos.Query>())),
                ("c", CreateSourceSchema(
                    "c",
                    b => b
                        .AddQueryType<CatalogInterface.Query>()
                        .AddType<CatalogInterface.Photo>()
                        .AddType<CatalogInterface.Video>(),
                    configureServices: services => services.AddSingleton(items))),
                ("d", CreateSourceSchema("d", b => b.AddQueryType<Owners.Query>())),
                ("r", CreateSourceSchema(
                    "r",
                    """
                    type Query {
                      itemById(id: Int!): Item @lookup @internal
                    }

                    type Item @key(fields: "id") {
                      id: Int!
                      media: Media @external
                      ownerLabel(
                        name: String @require(field: "media<Photo>.owner.name | media<Video>.owner.name")): String
                    }

                    interface Media {
                      owner: Owner @external
                    }

                    type Photo implements Media {
                      owner: Owner @external
                    }

                    type Video implements Media {
                      owner: Owner @external
                    }

                    type Owner {
                      name: String @external
                    }
                    """))
            ],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                media {
                  ... on Photo {
                    owner {
                      name
                    }
                  }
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
        Assert.Equal(1, items.Calls);
    }

    [Fact]
    public async Task Execute_Should_ReturnOwnerLabelOfEachItem_When_ListOrderChangesOnEveryCall()
    {
        // arrange
        var items = new Catalog.ItemList();
        using var gateway = await CreateCompositeSchemaAsync(
            [
                .. CreateDataSchemas(items),
                ("r", CreateSourceSchema(
                    "r",
                    b => b.AddQueryType<Labels.Query>().AddType<Labels.Photo>().AddType<Labels.Video>()))
            ],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel
                media {
                  ... on Photo {
                    owner {
                      name
                    }
                  }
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
        Assert.Equal(1, items.Calls);
    }

    private (string SchemaName, TestServer Server)[] CreateDataSchemas(Catalog.ItemList items)
        =>
        [
            ("b", CreateSourceSchema("b", b => b.AddQueryType<Photos.Query>())),
            (
                "c",
                CreateSourceSchema(
                    "c",
                    b => b.AddQueryType<Catalog.Query>().AddType<Catalog.Photo>().AddType<Catalog.Video>(),
                    configureServices: services => services.AddSingleton(items))),
            ("d", CreateSourceSchema("d", b => b.AddQueryType<Owners.Query>()))
        ];

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    // c lists item 1 (a photo), item 2 (a video) and item 3 (a photo). Every call rotates the list
    // by one, so that no order repeats within one operation. Video owners are served by c.
    public static class Catalog
    {
        public sealed class ItemList
        {
            private int _calls;

            public int Calls => _calls;

            public Item[] GetNext()
            {
                Item[] items = [new(1, "photo"), new(2, "video"), new(3, "photo")];
                var offset = Interlocked.Increment(ref _calls) - 1;
                return [.. items.Skip(offset % items.Length), .. items.Take(offset % items.Length)];
            }
        }

        public sealed class Query
        {
            public Item[] GetItems([Service] ItemList items) => items.GetNext();

            [Lookup]
            [Internal]
            public Item? GetItemById(int id) => new(id, id == 2 ? "video" : "photo");
        }

        [EntityKey("id")]
        public sealed record Item(int Id, [property: GraphQLIgnore] string Kind)
        {
            public IMedia? GetMedia() => Kind == "photo" ? new Photo(Id) : new Video(Id);
        }

        [UnionType("Media")]
        public interface IMedia;

        [EntityKey("id")]
        public sealed record Photo(int Id) : IMedia;

        [EntityKey("id")]
        public sealed record Video(int Id) : IMedia
        {
            public Owners.Owner? GetOwner() => new(100 + Id, $"Owner {100 + Id}");
        }
    }

    // The same catalog with Media as an interface.
    public static class CatalogInterface
    {
        public sealed class ItemList
        {
            private int _calls;

            public int Calls => _calls;

            public Item[] GetNext()
            {
                Item[] items = [new(1, "photo"), new(2, "video"), new(3, "photo")];
                var offset = Interlocked.Increment(ref _calls) - 1;
                return [.. items.Skip(offset % items.Length), .. items.Take(offset % items.Length)];
            }
        }

        public sealed class Query
        {
            public Item[] GetItems([Service] ItemList items) => items.GetNext();

            [Lookup]
            [Internal]
            public Item? GetItemById(int id) => new(id, id == 2 ? "video" : "photo");
        }

        [EntityKey("id")]
        public sealed record Item(int Id, [property: GraphQLIgnore] string Kind)
        {
            public IMedia? GetMedia() => Kind == "photo" ? new Photo(Id) : new Video(Id);
        }

        [InterfaceType("Media")]
        public interface IMedia
        {
            int Id { get; }
        }

        [EntityKey("id")]
        public sealed record Photo(int Id) : IMedia;

        [EntityKey("id")]
        public sealed record Video(int Id) : IMedia
        {
            public Owners.Owner? GetOwner() => new(100 + Id, $"Owner {100 + Id}");
        }
    }

    // b serves the owner of each photo as a key.
    public static class Photos
    {
        public sealed class Query
        {
            [Lookup]
            public Photo? GetPhotoById(int id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Photo(int Id)
        {
            public Owner? GetOwner() => new(100 + Id);
        }

        [EntityKey("id")]
        public sealed record Owner(int Id);
    }

    // d serves the name of each owner.
    public static class Owners
    {
        public sealed class Query
        {
            [Lookup]
            public Owner? GetOwnerById(int id) => new(id, $"Owner {id}");
        }

        [EntityKey("id")]
        public sealed record Owner(int Id, [property: Shareable] string? Name);
    }

    // r labels an item with the name of the owner of its media. It serves none of the fields below
    // the media and only declares them as external.
    public static class Labels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(int id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(int Id)
        {
            [ExternalField]
            public IMedia? GetMedia() => null;

            public string GetOwnerLabel(
                [Require("media<Photo>.owner.name | media<Video>.owner.name")] string? name)
                => $"Label: {name}";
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
