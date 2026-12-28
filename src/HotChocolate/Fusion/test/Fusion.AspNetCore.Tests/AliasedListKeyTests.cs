using System.Text.Json;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class AliasedListKeyTests : FusionTestBase
{
    private static readonly JsonSerializerOptions s_indented = new() { WriteIndented = true };

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public async Task Twin_Should_KeepItsCoverLabel_When_TheRootListKeyIsAliased(bool rotate, int start)
    {
        // arrange
        var order = new ListOrder(rotate, start);
        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("c", CreateSourceSchema("c", b => b.AddQueryType<Catalog.Query>(),
                configureServices: s => s.AddSingleton(order))),
            ("d", CreateSourceSchema("d", b => b.AddQueryType<Covers.Query>())),
            ("e", CreateSourceSchema("e", b => b.AddQueryType<Owners.Query>())),
            ("r", CreateSourceSchema("r", b => b.AddQueryType<Labels.Query>()))
        ], enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        const string operation = "{ items { i: id x0: title twin { id coverLabel } } }";

        // act
        using var result = await client.PostAsync(
            new OperationRequest(operation),
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(2, order.Calls);
        Assert.Equal(JsonValueKind.Undefined, response.Errors.ValueKind);
        var items = response.Data.GetProperty("items").EnumerateArray()
            .OrderBy(item => item.GetProperty("i").GetString(), StringComparer.Ordinal);
        JsonSerializer.Serialize(items, s_indented).MatchInlineSnapshot(
            """
            [
              {
                "i": "i1",
                "x0": "title i1",
                "twin": {
                  "id": "i2",
                  "coverLabel": "Cover: Owner of cover-i2"
                }
              },
              {
                "i": "i2",
                "x0": "title i2",
                "twin": {
                  "id": "i1",
                  "coverLabel": "Cover: Owner of cover-i1"
                }
              }
            ]
            """);
    }

    public sealed class ListOrder(bool rotate, int start)
    {
        private int _calls;

        public int Calls => _calls;

        public Catalog.Item[] GetItems()
        {
            var call = Interlocked.Increment(ref _calls) - 1;
            return (start + (rotate ? call : 0)) % 2 == 0
                ? [new("i1"), new("i2")]
                : [new("i2"), new("i1")];
        }
    }

    public static class Catalog
    {
        public sealed class Query
        {
            public Item[] GetItems([Service] ListOrder order) => order.GetItems();

            [Lookup]
            [Internal]
            public Item GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item([property: Shareable] string Id)
        {
            [Shareable]
            public string Title => "title " + Id;

            public Item Twin => new(Id == "i1" ? "i2" : "i1");

            public Cover Cover => new("cover-" + Id);
        }

        [EntityKey("id")]
        public sealed record Cover(string Id);
    }

    public static class Covers
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Cover GetCoverById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Cover(string Id)
        {
            public Owner Artist => new(Id);
        }

        [EntityKey("id")]
        public sealed record Owner(string Id);
    }

    public static class Owners
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Owner GetOwnerById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Owner(string Id)
        {
            public string Name => "Owner of " + Id;
        }
    }

    public static class Labels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item([property: Shareable] string Id)
        {
            [Shareable]
            public string Title => "title " + Id;

            public string? GetCoverLabel([Require("cover.artist.name")] string? name) => $"Cover: {name}";
        }
    }
}
