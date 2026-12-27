using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types.Composite;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireMissingValueTests : FusionTestBase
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

    private const string OwnerLabelAndTitleQuery =
        """
        {
          items {
            id
            ownerLabel
            title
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

    [Theory]
    [InlineData("m2", false)]
    [InlineData("media-null", false)]
    [InlineData("owner-null", false)]
    [InlineData("m2", true)]
    [InlineData("media-null", true)]
    [InlineData("owner-null", true)]
    public async Task Require_Should_CallRequiringSchemaForEachItem_When_RequiredValueIsPresentOrNull(
        string secondMedia,
        bool selectTitle)
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateCatalog<Catalog.Query>("m1", secondMedia),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(selectTitle ? OwnerLabelAndTitleQuery : OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: CreatePostFix(secondMedia, selectTitle));
    }

    [Theory]
    [InlineData("lookup-null", false)]
    [InlineData("lookup-error", false)]
    [InlineData("owner-error", false)]
    [InlineData("key-null", false)]
    [InlineData("lookup-null", true)]
    [InlineData("lookup-error", true)]
    [InlineData("owner-error", true)]
    [InlineData("key-null", true)]
    public async Task Require_Should_WithholdOnlyItemWithMissingValue_When_RequiredValueIsMissing(
        string secondMedia,
        bool selectTitle)
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateCatalog<Catalog.Query>("m1", secondMedia),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(selectTitle ? OwnerLabelAndTitleQuery : OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: CreatePostFix(secondMedia, selectTitle));
    }

    [Fact]
    public async Task Require_Should_WithholdOnlyItemWithMissingValue_When_RequiringFieldIsDeferred()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateCatalog<Catalog.Query>("m1", "lookup-null"),
            CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()));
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

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
    }

    [Fact]
    public async Task Require_Should_ReportOneErrorPerField_When_NonNullTitleOfWithheldItemIsNull()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateCatalog<NullableItemsCatalog.Query>("m1", "lookup-null"),
            CreateSourceSchema("r", b => b.AddQueryType<NonNullTitleLabels.Query>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelAndTitleQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_NullItemWithOneError_When_NonNullRequiringFieldLacksValue()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateCatalog<NullableItemsCatalog.Query>("m1", "lookup-null"),
            CreateSourceSchema("r", b => b.AddQueryType<NonNullOwnerLabels.Query>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_NullDataWithOneError_When_NonNullRequiringFieldInNonNullListLacksValue()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<Provider.Query>()),
            CreateCatalog<Catalog.Query>("m1", "lookup-null"),
            CreateSourceSchema("r", b => b.AddQueryType<NonNullOwnerLabels.Query>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData("m1", "lookup-null")]
    [InlineData("lookup-null", "lookup-null")]
    [InlineData("key-null", "key-null")]
    [InlineData("media-null", "key-null")]
    [InlineData("media-null", "lookup-null")]
    [InlineData("m1", "key-null")]
    public async Task Require_Should_WithholdOnlyItemsWithMissingValue_When_ChainedLookupLeavesValueMissing(
        string firstMedia,
        string secondMedia)
    {
        // arrange
        using var b = CreateSourceSchema("b", b => b.AddQueryType<ChainProvider.Query>());
        using var c = CreateCatalog<Catalog.Query>(firstMedia, secondMedia);
        using var d = CreateSourceSchema("d", b => b.AddQueryType<ChainOwners.Query>());
        using var r = CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("b", b), ("c", c), ("d", d), ("r", r)],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelAndTitleQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: $"{firstMedia}_{secondMedia}");
    }

    [Fact]
    public async Task Require_Should_WithholdItemOnlyFromOperationWithMissingValue_When_RequiringSchemaRunsBatch()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<CoverProvider.Query>()),
            CreateCatalog<CoverCatalog.Query>("m1", "lookup-null"),
            CreateSourceSchema("r", b => b.AddQueryType<CoverLabels.Query>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(CoverLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReportOneErrorPerField_When_FirstLookupOfChainIsOffline()
    {
        // arrange
        using var b = CreateSourceSchema("b", b => b.AddQueryType<ChainProvider.Query>(), isOffline: true);
        using var c = CreateCatalog<Catalog.Query>("m1", "m2");
        using var d = CreateSourceSchema("d", b => b.AddQueryType<ChainOwners.Query>());
        using var r = CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("b", b), ("c", c), ("d", d), ("r", r)],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelAndTitleQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReportErrorOnlyForOperationOfOfflineLookup_When_RequiringSchemaRunsBatch()
    {
        // arrange
        using var b = CreateSourceSchema("b", b => b.AddQueryType<MediaOnlyProvider.Query>(), isOffline: true);
        using var c = CreateCatalog<CoverCatalog.Query>("m1", "m2");
        using var e = CreateSourceSchema("e", b => b.AddQueryType<CoverOnlyProvider.Query>());
        using var r = CreateSourceSchema("r", b => b.AddQueryType<CoverLabels.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("b", b), ("c", c), ("e", e), ("r", r)],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(CoverLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReportOneErrorPerItem_When_RequiredFieldIsInBatchThatSkipsEveryOperation()
    {
        // arrange
        // the batch of r skips ownerLabel because b is offline and coverLabel because it is excluded
        using var b = CreateSourceSchema("b", b => b.AddQueryType<MediaOnlyProvider.Query>(), isOffline: true);
        using var c = CreateCatalog<CoverCatalog.Query>("m1", "m2");
        using var e = CreateSourceSchema("e", b => b.AddQueryType<CoverOnlyProvider.Query>());
        using var r = CreateSourceSchema("r", b => b.AddQueryType<CoverLabels.Query>());
        using var s = CreateSourceSchema("s", b => b.AddQueryType<LabelSummaries.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("b", b), ("c", c), ("e", e), ("r", r), ("s", s)],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($includeCoverLabel: Boolean!) {
              items {
                id
                summary
                coverLabel @include(if: $includeCoverLabel)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["includeCoverLabel"] = false });

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData("lookup-error")]
    [InlineData("all")]
    public async Task Require_Should_ReportOnlyErrorOfSourceSchema_When_ValueIsBelowObjectOfAnotherLookup(string mode)
    {
        // arrange
        using var a = CreateSourceSchema("a", b => b.AddQueryType<AnchorProducts.Query>());
        using var c = CreateSourceSchema(
            "c",
            b => b.AddQueryType<AnchorDetails.Query>(),
            configureServices: services => services.AddSingleton(new AnchorDetails.Setup(mode)));
        using var b = CreateSourceSchema("b", b => b.AddQueryType<AnchorEstimates.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("a", a), ("c", c), ("b", b)],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              products {
                id
                details {
                  shippingEstimate
                }
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: mode);
    }

    [Fact]
    public async Task Require_Should_NullItemWithOneError_When_TypedMediaWithoutLookupIsNull()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<RequireTypeConditionTests.Provider.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<TypedCatalog.Query>()
                    .AddType<RequireTypeConditionTests.Catalog.Photo>()
                    .AddType<RequireTypeConditionTests.Catalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<RequireTypeConditionTests.NonNullLabels.Query>()
                    .AddType<RequireTypeConditionTests.NonNullLabels.Photo>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReportOneErrorPerField_When_PhotoLookupFails()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(
            CreateSourceSchema("b", b => b.AddQueryType<FailingPhotoProvider.Query>()),
            CreateSourceSchema(
                "c",
                b => b
                    .AddQueryType<RequireTypeConditionTests.NullableItemsCatalog.Query>()
                    .AddType<RequireTypeConditionTests.Catalog.Photo>()
                    .AddType<RequireTypeConditionTests.Catalog.Video>()),
            CreateSourceSchema(
                "r",
                b => b
                    .AddQueryType<RequireTypeConditionTests.NonNullLabels.Query>()
                    .AddType<RequireTypeConditionTests.NonNullLabels.Photo>()));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(OwnerLabelQuery);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    private static string CreatePostFix(string secondMedia, bool selectTitle)
        => selectTitle ? secondMedia + "_title" : secondMedia;

    private TestServer CreateCatalog<TQuery>(string firstMedia, string secondMedia)
        where TQuery : class
        => CreateSourceSchema(
            "c",
            b => b.AddQueryType<TQuery>(),
            configureServices: services => services.AddSingleton(new Catalog.Setup(firstMedia, secondMedia)));

    private Task<Gateway> CreateGatewayAsync(TestServer b, TestServer c, TestServer r)
        => CreateCompositeSchemaAsync(
            [("b", b), ("c", c), ("r", r)],
            enableGlobalObjectIdentification: false);

    private static Task<GraphQLHttpResponse> PostAsync(GraphQLHttpClient client, OperationRequest request)
        => client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

    // c lists i1 and i2 with the media that the setup names: "media-null" is no media,
    // "key-null" is a media without id, and any other name is the id of the media.
    public static class Catalog
    {
        public sealed record Setup(string FirstMedia, string SecondMedia);

        public sealed class Query
        {
            public List<Item> GetItems([Service] Setup setup)
                => [new("i1", CreateMedia(setup.FirstMedia)), new("i2", CreateMedia(setup.SecondMedia))];
        }

        public sealed record Item([property: Shareable] string Id, Media? Media);

        public sealed record Media([property: Shareable] string? Id);

        public static Media? CreateMedia(string name)
            => name switch
            {
                "media-null" => null,
                "key-null" => new Media(null),
                _ => new Media(name)
            };
    }

    // Like Catalog, with items as a nullable list of nullable items.
    public static class NullableItemsCatalog
    {
        public sealed class Query
        {
            public List<Catalog.Item?>? GetItems([Service] Catalog.Setup setup)
                => [
                    new("i1", Catalog.CreateMedia(setup.FirstMedia)),
                    new("i2", Catalog.CreateMedia(setup.SecondMedia))
                ];
        }
    }

    // b serves the owner of each media; the media and owner ids name what goes wrong.
    public static class Provider
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Media? GetMediaById(string id)
                => id switch
                {
                    "lookup-null" => null,
                    "lookup-error" => throw new GraphQLException("The media could not be loaded."),
                    _ => new Media(id)
                };
        }

        public sealed record Media([property: Shareable] string Id)
        {
            public Owner? GetOwner()
                => Id switch
                {
                    "owner-null" => null,
                    "owner-error" => throw new GraphQLException("The owner could not be loaded."),
                    _ => new Owner("Owner of " + Id)
                };
        }

        public sealed record Owner(string? Name);
    }

    // b serves the owner of each media as a key only.
    public static class ChainProvider
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Media? GetMediaById(string id) => id == "lookup-null" ? null : new Media(id);
        }

        public sealed record Media([property: Shareable] string Id)
        {
            public Owner? GetOwner() => new("o-" + Id);
        }

        public sealed record Owner([property: Shareable] string Id);
    }

    // d serves the name of each owner.
    public static class ChainOwners
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Owner? GetOwnerById(string id) => new(id, "Name of " + id);
        }

        public sealed record Owner([property: Shareable] string Id, string? Name);
    }

    // r serves the title and the owner label of each item.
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
            public string? GetTitle() => "Title of " + Id;

            public string? GetOwnerLabel([Require("media.owner.name")] string? name)
                => $"Label: {name ?? "none"}";
        }
    }

    // Like Labels, with a non-null title.
    public static class NonNullTitleLabels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        public sealed record Item([property: Shareable] string Id)
        {
            public string GetTitle() => "Title of " + Id;

            public string? GetOwnerLabel([Require("media.owner.name")] string? name)
                => $"Label: {name ?? "none"}";
        }
    }

    // Like Labels, with a non-null owner label.
    public static class NonNullOwnerLabels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        public sealed record Item([property: Shareable] string Id)
        {
            public string? GetTitle() => "Title of " + Id;

            public string GetOwnerLabel([Require("media.owner.name")] string? name)
                => $"Label: {name ?? "none"}";
        }
    }

    // c lists i1 and i2 with the media that the setup names and the covers c1 and c2.
    public static class CoverCatalog
    {
        public sealed class Query
        {
            public List<Item> GetItems([Service] Catalog.Setup setup)
                => [
                    new("i1", Catalog.CreateMedia(setup.FirstMedia), new Cover("c1")),
                    new("i2", Catalog.CreateMedia(setup.SecondMedia), new Cover("c2"))
                ];
        }

        public sealed record Item([property: Shareable] string Id, Catalog.Media? Media, Cover? Cover);

        public sealed record Cover([property: Shareable] string Id);
    }

    // b serves the owner of each media and each cover through two internal lookups.
    public static class CoverProvider
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Provider.Media? GetMediaById(string id) => id == "lookup-null" ? null : new(id);

            [Lookup]
            [Internal]
            public Cover? GetCoverById(string id) => new(id);
        }

        public sealed record Cover([property: Shareable] string Id)
        {
            public Provider.Owner? GetOwner() => new("Owner of " + Id);
        }
    }

    // b serves the owner of each media.
    public static class MediaOnlyProvider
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

        public sealed record Owner([property: Shareable] string? Name);
    }

    // e serves the owner of each cover.
    public static class CoverOnlyProvider
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Cover? GetCoverById(string id) => new(id);
        }

        public sealed record Cover([property: Shareable] string Id)
        {
            public MediaOnlyProvider.Owner? GetOwner() => new("Owner of " + Id);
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

    // s summarizes each item with the owner label that r computes.
    public static class LabelSummaries
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        public sealed record Item([property: Shareable] string Id)
        {
            public string? GetSummary([Require("ownerLabel")] string? label)
                => $"Summary: {label ?? "none"}";
        }
    }

    // a lists the products 1 and 2.
    public static class AnchorProducts
    {
        public sealed class Query
        {
            public List<Product> GetProducts() => [new(1), new(2)];
        }

        public sealed record Product([property: Shareable] int Id);
    }

    // c serves the weight of the details of each product; the setup names what goes wrong for product 2.
    public static class AnchorDetails
    {
        public sealed record Setup(string Mode);

        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Product? GetProductById(int id, [Service] Setup setup)
                => (id, setup.Mode) is (2, "lookup-error")
                    ? throw new GraphQLException("The product could not be loaded.")
                    : new Product(id);
        }

        public sealed record Product([property: Shareable] int Id)
        {
            [Shareable]
            public Details? GetDetails() => new(Id * 10);
        }

        public sealed record Details(int Weight);
    }

    // b serves the shipping estimate of the details of each product from their weight.
    public static class AnchorEstimates
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Product? GetProductById(int id) => new(id);
        }

        public sealed record Product([property: Shareable] int Id)
        {
            [Shareable]
            public Details? GetDetails() => new();
        }

        public sealed class Details
        {
            public int? GetShippingEstimate([Require("weight")] int weight) => weight * 2;
        }
    }

    // c lists i1 with the photo m1 and i2 without media, as a nullable list of nullable items.
    public static class TypedCatalog
    {
        public sealed class Query
        {
            public List<Item?>? GetItems() => [new("i1"), new("i2")];

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public RequireTypeConditionTests.Catalog.IMedia? GetMedia()
                => Id == "i1" ? new RequireTypeConditionTests.Catalog.Photo("m1") : null;
        }
    }

    // b fails the lookup of every photo.
    public static class FailingPhotoProvider
    {
        public sealed class Query
        {
            [Lookup]
            public RequireTypeConditionTests.Provider.Photo? GetPhotoById(string id)
                => throw new GraphQLException("The photo could not be loaded.");

            [Lookup]
            public RequireTypeConditionTests.Provider.Owner? GetOwnerById(string id)
                => new(id, id == "o1" ? "Ola" : "Ada");
        }
    }
}
