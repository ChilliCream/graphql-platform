using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireNestedLookupKeyTests : FusionTestBase
{
    [Fact]
    public async Task Require_Should_ReadPhotoOwnerFromLookup_When_QueryFieldHasNoParentLookup()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(new Catalog.CallCounter());
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel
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

    [Fact]
    public async Task Require_Should_ReadPhotoOwnerFromLookup_When_MutationFieldHasNoParentLookup()
    {
        // arrange
        var counter = new Catalog.CallCounter();
        using var gateway = await CreateGatewayAsync(counter);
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

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, counter.Calls);
    }

    private Task<Gateway> CreateGatewayAsync(Catalog.CallCounter counter)
        => CreateCompositeSchemaAsync(
            [
                ("b", CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>())),
                ("c", CreateSourceSchema(
                    "c",
                    b => b
                        .AddQueryType<Catalog.Query>()
                        .AddMutationType<Catalog.Mutation>()
                        .AddType<Catalog.Photo>()
                        .AddType<Catalog.Video>(),
                    configureServices: services => services.AddSingleton(counter))),
                ("r", CreateSourceSchema(
                    "r",
                    b => b
                        .AddQueryType<Labels.Query>()
                        .AddType<Labels.Photo>()))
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

    // c lists i1 with the photo m1 and i2 with the video m2, creates i1, has no lookup for Item
    // and serves the owner Ada of m2.
    public static class Catalog
    {
        public sealed class Query
        {
            public List<Item> GetItems() => [new("i1"), new("i2")];
        }

        public sealed class Mutation
        {
            public Item CreateItem([Service] CallCounter counter)
            {
                counter.Increment();
                return new Item("i1");
            }
        }

        public sealed class CallCounter
        {
            private int _calls;

            public int Calls => _calls;

            public void Increment() => Interlocked.Increment(ref _calls);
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
    public static class Provider
    {
        public sealed class Query
        {
            [Lookup]
            public Photo? GetPhotoById(string id) => new(id);

            [Lookup]
            public Owner? GetOwnerById(string id) => new(id, "Ola");
        }

        [EntityKey("id")]
        public sealed record Photo(string Id)
        {
            public Owner? Owner => new("o1", "Ola");
        }

        [EntityKey("id")]
        public sealed record Owner(string Id, [property: Shareable] string? Name);
    }

    // r labels an item with the name of the owner of its photo.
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
}
