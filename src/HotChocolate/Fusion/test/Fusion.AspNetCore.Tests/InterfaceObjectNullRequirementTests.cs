using System.Collections.Concurrent;
using HotChocolate.Transport.Http;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Relay;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class InterfaceObjectNullRequirementTests : FusionTestBase
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Execute_Should_WithholdRequirements_When_AValueSourceFails(bool failedFirst, bool upgrade)
    {
        // arrange
        var calls = new ConcurrentQueue<(string Field, int? Value)>();
        using var gateway = await CreateGatewayAsync(
            calls,
            upgrade,
            failedFirst ? "@error" : "@null",
            failedFirst ? "@null" : "@error");
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        // act
        using var response = await client.PostAsync(
            """
            {
              trendingMedia {
                __typename
                views
                dims { w }
                ... on Book {
                  costH
                  costW
                  dims { h }
                }
              }
            }
            """,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);
        using var result = await response.ReadAsResultAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Empty(calls);
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "trendingMedia": {
                  "__typename": "Book",
                  "views": 123,
                  "dims": null,
                  "costH": null,
                  "costW": null
                }
              },
              "errors": [
                {
                  "message": "A value that this field requires is not available.",
                  "path": [
                    "trendingMedia",
                    "costH"
                  ]
                },
                {
                  "message": "A value that this field requires is not available.",
                  "path": [
                    "trendingMedia",
                    "costW"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "trendingMedia",
                    "dims"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Execute_Should_PassNullToRequirement_When_IdentityLookupDoesNotSelectTheValue(bool upgrade)
    {
        // arrange
        var calls = new ConcurrentQueue<(string Field, int? Value)>();
        using var gateway = await CreateGatewayAsync(calls, upgrade, "@null", "@null");
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        // act
        using var response = await client.PostAsync(
            """
            {
              shelf {
                cost
                trendingMedia {
                  __typename
                  views
                  dims { w }
                  identity
                }
              }
            }
            """,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);
        using var result = await response.ReadAsResultAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new (string, int?)[] { ("shelf", null) }, calls);
        Assert.Equal("from-null", result.Data.GetProperty("shelf").GetProperty("cost").GetString());
    }

    private async Task<Gateway> CreateGatewayAsync(
        ConcurrentQueue<(string Field, int? Value)> calls,
        bool upgrade,
        string firstOutcome,
        string lookupOutcome)
    {
        var mediaType = upgrade ? "Media" : "Book";
        var lookupTypes = upgrade
            ? $$"""
               directive @implement on FIELD_DEFINITION
               interface Media { id: ID! identity: String! dims: Dims }
               type Book implements Media @key(fields: "id") {
                 id: ID! identity: String! dims: Dims @implement {{lookupOutcome}}
               }
               type Movie implements Media @key(fields: "id") {
                 id: ID! identity: String! dims: Dims @implement {{lookupOutcome}}
               }
               """
            : $$"""
               type Book @key(fields: "id") { id: ID! identity: String! dims: Dims {{lookupOutcome}} }
               """;
        var lookup = CreateSourceSchema(
            "A",
            $$"""
              type Query { mediaById(id: ID!): {{mediaType}} @lookup }
              {{lookupTypes}}
              type Dims { h: Int w: Int }
              """);
        var standInType = upgrade ? "Media @interfaceObject" : "Book";
        var first = CreateSourceSchema(
            "B",
            $$"""
              type Query {
                shelf: Shelf!
                trendingMedia: {{mediaType}}! @provides(fields: "dims { w }")
                mediaByKey(id: ID!): {{mediaType}} @lookup @internal
              }
              type Shelf @key(fields: "id") {
                id: ID!
                trendingMedia: {{mediaType}}! @provides(fields: "dims { w }")
              }
              type {{standInType}} @key(fields: "id") {
                id: ID! views: Int! dims: Dims @external {{firstOutcome}}
              }
              type Dims { w: Int @external }
              """);
        var costs = CreateSourceSchema(
            "C",
            b => b.AddQueryType<Query>()
                .AddObjectType<Book>(t => t.Field(x => x.Dims).Directive(External.Instance))
                .AddObjectType<Dims>(t =>
                {
                    t.Field(x => x.H).Directive(External.Instance);
                    t.Field(x => x.W).Directive(External.Instance);
                }),
            configureServices: s => s.AddSingleton(calls));
        return await CreateCompositeSchemaAsync(
            [("A", lookup), ("B", first), ("C", costs)],
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false);
    }

    public sealed class Query
    {
        [Lookup, Internal]
        public Shelf? GetShelfById([ID] string id) => new(id);

        [Lookup, Internal]
        public Book? GetBookById([ID] string id) => new(id);
    }

    [EntityKey("id")]
    public sealed record Shelf([property: ID] string Id)
    {
        public string? GetCost(
            [Require("trendingMedia.dims.w")] int? w,
            [Require("trendingMedia.identity")] string? identity,
            [Service] ConcurrentQueue<(string Field, int? Value)> calls)
        {
            calls.Enqueue(("shelf", w));
            return w?.ToString() ?? "from-null";
        }
    }

    [EntityKey("id")]
    public sealed record Book([property: ID] string Id)
    {
        public Dims? Dims => null;

        public string? GetCostH([Require("dims.h")] int? h, [Service] ConcurrentQueue<(string, int?)> calls)
        {
            calls.Enqueue(("h", h));
            return h?.ToString() ?? "from-null";
        }

        public string? GetCostW([Require("dims.w")] int? w, [Service] ConcurrentQueue<(string, int?)> calls)
        {
            calls.Enqueue(("w", w));
            return w?.ToString() ?? "from-null";
        }
    }

    public sealed record Dims(int? W, int? H);
}
