using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class LookupMissingKeyTests : FusionTestBase
{
    [Fact]
    public async Task Lookup_Should_NullOnlyMediaWithMissingKey_When_KeyOfOneMediaWasNeverWritten()
    {
        // arrange
        // Without an owner lookup, the null that c returns for the owner of the photo is not written.
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<PhotoProvider.Query>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = CreateRequest();

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Should_NullOnlyMediaWithNullKey_When_KeyOfOneMediaIsNull()
    {
        // arrange
        // With an owner lookup, the null that c returns for the owner of the photo is written.
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<RequireTypeConditionTests.Provider.Query>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = CreateRequest();

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    private static OperationRequest CreateRequest()
        => new(
            """
            {
              items {
                id
                media {
                  ownerLabel
                }
              }
            }
            """);

    private Task<Gateway> CreateGatewayAsync(TestServer b)
        => CreateCompositeSchemaAsync(
            [
                ("b", b),
                ("c", CreateSourceSchema(
                    "c",
                    b => b
                        .AddQueryType<RequireTypeConditionTests.Catalog.Query>()
                        .AddType<RequireTypeConditionTests.Catalog.Photo>()
                        .AddType<RequireTypeConditionTests.Catalog.Video>())),
                ("r", CreateSourceSchema(
                    "r",
                    b => b
                        .AddQueryType<MediaLabels.Query>()
                        .AddType<MediaLabels.Photo>()
                        .AddType<MediaLabels.Video>()))
            ],
            enableGlobalObjectIdentification: false);

    private static Task<GraphQLHttpResponse> PostAsync(GraphQLHttpClient client, OperationRequest request)
        => client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

    public static class PhotoProvider
    {
        public sealed class Query
        {
            [Lookup]
            public RequireTypeConditionTests.Provider.Photo? GetPhotoById(string id) => new(id);
        }
    }

    public static class MediaLabels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public IMedia? GetMediaByOwnerId([Is("owner.id")] string ownerId)
                => ownerId == "o1" ? new Photo(ownerId) : new Video(ownerId);
        }

        [InterfaceType("Media")]
        public interface IMedia
        {
            string OwnerLabel { get; }
        }

        public sealed class Photo(string ownerId) : IMedia
        {
            public string OwnerLabel => $"Owner {ownerId}";
        }

        public sealed class Video(string ownerId) : IMedia
        {
            public string OwnerLabel => $"Owner {ownerId}";
        }
    }
}
