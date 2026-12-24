using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireNestedListTests : FusionTestBase
{
    [Fact]
    public async Task Require_Should_PassListOfLists_When_MapSelectsScalarFromListOfLists()
    {
        // arrange
        // Every item has the tag groups [[t1, t2], [t3]], so each label is [[t1,t2],[t3]].
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("c", CreateSourceSchema("c", b => b.AddQueryType<Catalog.Query>())),
                ("r", CreateSourceSchema("r", b => b.AddQueryType<ScalarLabels.Query>()))
            ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { id tagLabel } }");
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_PassListOfInputLists_When_MapSelectsObjectFromListOfLists()
    {
        // arrange
        // Every item has the tag groups [[t1, t2], [t3]], so each label is [[t1,t2],[t3]].
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("c", CreateSourceSchema("c", b => b.AddQueryType<Catalog.Query>())),
                ("r", CreateSourceSchema("r", b => b.AddQueryType<InputLabels.Query>()))
            ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { id tagLabel } }");
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_PassNullInnerList_When_ArgumentAllowsNullInnerList()
    {
        // arrange
        // i1 has [[a1], null, [a2, a3]], i2 has [null] and i3 has [[a4]].
        // The labels are [[a1],null,[a2,a3]], [null] and [[a4]].
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("c", CreateSourceSchema("c", b => b.AddQueryType<Catalog.Query>())),
                ("r", CreateSourceSchema("r", b => b.AddQueryType<NullableInnerLabels.Query>()))
            ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { id tagLabel } }");
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_SkipEntity_When_InnerListIsNullAndArgumentForbidsNullInnerList()
    {
        // arrange
        // i1 and i2 have a null inner list, which the argument [[String]!]! cannot take,
        // so only i3 gets the label [[a4]]. The other two are null.
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("c", CreateSourceSchema("c", b => b.AddQueryType<Catalog.Query>())),
                ("r", CreateSourceSchema("r", b => b.AddQueryType<NonNullInnerLabels.Query>()))
            ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { id tagLabel } }");
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_PassEmptyLists_When_OuterOrInnerListIsEmpty()
    {
        // arrange
        // i1 has [], i2 has [[]] and i3 has [[e1], []]. The labels are [], [[]] and [[e1],[]].
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("c", CreateSourceSchema("c", b => b.AddQueryType<Catalog.Query>())),
                ("r", CreateSourceSchema("r", b => b.AddQueryType<EmptyLabels.Query>()))
            ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { id tagLabel } }");
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_PassNull_When_OuterListIsNull()
    {
        // arrange
        // i1 has [[o1]], i2 has null and i3 has [[o2, o3], [o4]].
        // The labels are [[o1]], null and [[o2,o3],[o4]].
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("c", CreateSourceSchema("c", b => b.AddQueryType<Catalog.Query>())),
                ("r", CreateSourceSchema("r", b => b.AddQueryType<OptionalLabels.Query>()))
            ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { id tagLabel } }");
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_PassListOfLists_When_RowsRunThroughOperationBatchNode()
    {
        // arrange
        // The two root fields need the same lookup on r, which request grouping merges into one batch node.
        // Every item has the tag groups [[t1, t2], [t3]], so each label is [[t1,t2],[t3]].
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("c", CreateSourceSchema("c", b => b.AddQueryType<Catalog.Query>())),
                ("r", CreateSourceSchema("r", b => b.AddQueryType<ScalarLabels.Query>()))
            ],
            configureGatewayBuilder: b => b.ModifyPlannerOptions(o => o.EnableRequestGrouping = true));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { id tagLabel } featured { id tagLabel } }");
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    private static string Render(IEnumerable<IEnumerable<string?>?>? groups)
        => groups is null
            ? "null"
            : "["
                + string.Join(
                    ",",
                    groups.Select(g => g is null ? "null" : "[" + string.Join(",", g.Select(n => n ?? "null")) + "]"))
                + "]";

    private static string Render(IEnumerable<IEnumerable<TagInput?>?>? groups)
        => Render(groups?.Select(g => g?.Select(t => t?.Name)));

    public sealed record TagInput(string? Name);

    public static class Catalog
    {
        public sealed class Query
        {
            public List<Item> GetItems() => [new("i1"), new("i2"), new("i3")];

            public Item GetFeatured() => new("i1");

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public List<List<Tag>> GetTagGroups() => [[new("t1"), new("t2")], [new("t3")]];

            public List<List<Tag>?> GetNullableGroups()
                => Id switch
                {
                    "i1" => [[new("a1")], null, [new("a2"), new("a3")]],
                    "i2" => [null],
                    _ => [[new("a4")]]
                };

            public List<List<Tag>> GetEmptyGroups()
                => Id switch
                {
                    "i1" => [],
                    "i2" => [[]],
                    _ => [[new("e1")], []]
                };

            public List<List<Tag>>? GetOptionalGroups()
                => Id switch
                {
                    "i1" => [[new("o1")]],
                    "i2" => null,
                    _ => [[new("o2"), new("o3")], [new("o4")]]
                };
        }

        public sealed record Tag(string Name);
    }

    public static class ScalarLabels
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
            public string GetTagLabel([Require("tagGroups[[name]]")] List<List<string?>?>? names) => Render(names);
        }
    }

    public static class InputLabels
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
            public string GetTagLabel([Require("tagGroups[[{ name }]]")] List<List<TagInput?>?>? tags) => Render(tags);
        }
    }

    public static class NullableInnerLabels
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
            public string GetTagLabel([Require("nullableGroups[[name]]")] List<List<string?>?> names)
                => Render(names);
        }
    }

    public static class NonNullInnerLabels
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
            public string? GetTagLabel([Require("nullableGroups[[name]]")] List<List<string?>> names)
                => Render(names);
        }
    }

    public static class EmptyLabels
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
            public string GetTagLabel([Require("emptyGroups[[name]]")] List<List<string?>?>? names) => Render(names);
        }
    }

    public static class OptionalLabels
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
            public string GetTagLabel([Require("optionalGroups[[name]]")] List<List<string?>?>? names)
                => Render(names);
        }
    }
}
