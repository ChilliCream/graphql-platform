using HotChocolate.Buffers;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Nodes;

public sealed class ResultSelectionSetTests : FusionTestBase
{
    private const string ContentSchema =
        """
        # name: test
        type Query { content: Content }
        interface Content { detail: Detail }
        type Article implements Content { detail: Detail }
        type Video implements Content { detail: Detail }
        type Detail { id: ID! title: String duration: Int nested: Detail }
        """;

    [Fact]
    public void TryGetChild_Should_MergeOnlyApplicableSelections_When_RuntimeTypeChanges()
    {
        // arrange
        var schema = ComposeSchema(ContentSchema);
        var selectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Syntax.ParseSelectionSet(
                """
                {
                  detail { id }
                  ... on Article { detail { title } }
                  ... on Video { detail { duration } }
                }
                """),
            schema);
        var article = schema.Types.GetType<FusionObjectTypeDefinition>("Article");
        var video = schema.Types.GetType<FusionObjectTypeDefinition>("Video");

        // act
        var articleFields = selectionSet.TryGetChild("detail", article);
        var videoFields = selectionSet.TryGetChild("detail", video);

        // assert
        Assert.Equal(["id", "title"], articleFields!.ResponseNames.ToArray());
        Assert.Equal(["id", "duration"], videoFields!.ResponseNames.ToArray());
    }

    [Fact]
    public void TryGetChild_Should_ShareMergedChildren_When_TypesMatchTheSameFragments()
    {
        // arrange
        var schema = ComposeSchema(ContentSchema);
        var selectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Syntax.ParseSelectionSet(
                """
                {
                  detail { id }
                  ... on Content { detail { title } }
                }
                """),
            schema);
        var content = schema.Types.GetType<FusionInterfaceTypeDefinition>("Content");
        var article = schema.Types.GetType<FusionObjectTypeDefinition>("Article");
        var video = schema.Types.GetType<FusionObjectTypeDefinition>("Video");

        // act
        var detail = selectionSet.TryGetChild("detail", content);

        // assert
        Assert.Equal(["id", "title"], detail!.ResponseNames.ToArray());
        Assert.Same(detail, selectionSet.TryGetChild("detail", article));
        Assert.Same(detail, selectionSet.TryGetChild("detail", video));
    }

    [Fact]
    public void TryGetChild_Should_KeepUnconditionalFields_When_NoTypeConditionMatches()
    {
        // arrange
        var schema = ComposeSchema(ContentSchema);
        var selectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Syntax.ParseSelectionSet(
                """
                {
                  detail { id }
                  ... {
                    detail { title }
                    ... on Video { detail { duration } }
                  }
                }
                """),
            schema);
        var article = schema.Types.GetType<FusionObjectTypeDefinition>("Article");
        var video = schema.Types.GetType<FusionObjectTypeDefinition>("Video");

        // act
        var articleFields = selectionSet.TryGetChild("detail", article);
        var videoFields = selectionSet.TryGetChild("detail", video);

        // assert
        Assert.Equal(["id", "title"], articleFields!.ResponseNames.ToArray());
        Assert.Equal(["id", "title", "duration"], videoFields!.ResponseNames.ToArray());
    }

    [Fact]
    public void TryGetChild_Should_MergeRepeatedDirectFields_When_FragmentDoesNotMatch()
    {
        // arrange
        var schema = ComposeSchema(ContentSchema);
        var selectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Syntax.ParseSelectionSet(
                """
                {
                  detail { id }
                  detail { title }
                  ... on Video { __typename }
                }
                """),
            schema);
        var article = schema.Types.GetType<FusionObjectTypeDefinition>("Article");

        // act
        var detail = selectionSet.TryGetChild("detail", article);

        // assert
        Assert.Equal(["id", "title"], detail!.ResponseNames.ToArray());
    }

    [Fact]
    public void TryGetChild_Should_MergeMatchingFields_When_AbstractConditionsOverlap()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query { content: Content }
            interface Content { detail: Detail }
            interface Titled { detail: Detail }
            interface Timed { detail: Detail }
            type Article implements Content & Titled { detail: Detail }
            type Video implements Content & Titled & Timed { detail: Detail }
            type Clip implements Content & Titled & Timed { detail: Detail }
            type Song implements Content & Timed { detail: Detail }
            type Image implements Content { detail: Detail }
            type Detail { id: ID! title: String duration: Int }
            """);
        var selectionSet = ResultSelectionSet.CreateFromPlan(
            Utf8GraphQLParser.Syntax.ParseSelectionSet(
                """
                {
                  detail { id }
                  ... on Titled { detail { title } }
                  ... on Timed { detail { duration } }
                }
                """),
            schema);

        // act
        ResultSelectionSet Detail(string name)
            => selectionSet.TryGetChild("detail", schema.Types.GetType<FusionObjectTypeDefinition>(name))!;

        // assert
        Assert.Equal(["id"], Detail("Image").ResponseNames.ToArray());
        Assert.Equal(["id", "title"], Detail("Article").ResponseNames.ToArray());
        Assert.Equal(["id", "duration"], Detail("Song").ResponseNames.ToArray());
        Assert.Equal(["id", "title", "duration"], Detail("Video").ResponseNames.ToArray());
        Assert.Same(Detail("Video"), Detail("Clip"));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void GetLookup_Should_MergeNestedConcreteSelections_When_InterfaceAlsoMatches(int count)
    {
        // arrange
        var names = Enumerable.Range(0, count).Select(i => $"Item{i}").ToArray();
        var types = names.Select(name => $"type {name} implements Content {{ detail: Detail }}");
        var schema = ComposeSchema(
            $$"""
            # name: test
            type Query { content: Content }
            interface Content { detail: Detail }
            {{string.Join("\n", types)}}
            type Other implements Content { detail: Detail }
            type Detail { id: ID! title: String }
            """);
        var fragments = names.Select(name => $"... on {name} {{ detail {{ {name}: title }} }}");
        var set = ResultSelectionSet.Create(
            Utf8GraphQLParser.Syntax.ParseSelectionSet(
                $$"""
                {
                  ... on Content {
                    detail { id }
                    {{string.Join("\n", fragments)}}
                  }
                }
                """),
            schema);

        // act
        string[] Fields(string name)
            => set.GetLookup(schema.Types.GetType<FusionObjectTypeDefinition>(name))
                .TryGetChild("detail")!.ResponseNames.ToArray();

        // assert
        Assert.Equal(["id"], Fields("Other"));
        Assert.All(names, name => Assert.Equal(["id", name], Fields(name)));
    }

    [Fact]
    public void GetLookup_Should_IgnoreNestedConditions_When_OuterFragmentDoesNotMatch()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query { content: Content }
            interface Content { detail: Detail }
            interface Titled { detail: Detail }
            interface Timed { detail: Detail }
            type Article implements Content & Titled { detail: Detail }
            type Video implements Content & Titled & Timed { detail: Detail }
            type Song implements Content & Timed { detail: Detail }
            type Image implements Content { detail: Detail }
            type Detail { id: ID! title: String duration: Int }
            """);
        var set = ResultSelectionSet.Create(
            Utf8GraphQLParser.Syntax.ParseSelectionSet(
                """
                {
                  detail { id }
                  ... on Content { detail { title } }
                  ... on Titled {
                    ... on Timed { detail { duration } }
                  }
                }
                """),
            schema);
        var song = schema.Types.GetType<FusionObjectTypeDefinition>("Song");
        var image = schema.Types.GetType<FusionObjectTypeDefinition>("Image");
        var video = schema.Types.GetType<FusionObjectTypeDefinition>("Video");

        // act
        var lookup = set.GetLookup(song);

        // assert
        Assert.Same(lookup, set.GetLookup(image));
        Assert.Equal(["id", "title"], lookup.TryGetChild("detail")!.ResponseNames.ToArray());
        Assert.Equal(
            ["id", "title", "duration"],
            set.GetLookup(video).TryGetChild("detail")!.ResponseNames.ToArray());
    }

    [Fact]
    public void GetLookup_Should_ShareNestedMatches_When_TypesImplementUnrelatedInterfaces()
    {
        // arrange
        var features = Enumerable.Range(0, 80)
            .Select(i => $"interface Feature{i} {{ detail: Detail }}");
        var schema = ComposeSchema(
            $$"""
            # name: test
            type Query { content: Content }
            interface Content { detail: Detail }
            {{string.Join("\n", features)}}
            type Article implements Content & Feature0 & Feature79 { detail: Detail }
            type Book implements Content & Feature1 & Feature79 { detail: Detail }
            type Video implements Content & Feature2 & Feature79 { detail: Detail }
            type Image implements Content & Feature3 { detail: Detail }
            type Detail { id: ID! title: String duration: Int }
            """);
        var set = ResultSelectionSet.CreateFromPlan(
            Utf8GraphQLParser.Syntax.ParseSelectionSet(
                """
                {
                  detail { id }
                  ... on Content {
                    ... on Feature79 {
                      detail { title }
                      ... on Video { detail { duration } }
                    }
                  }
                }
                """),
            schema);

        // act
        ResultSelectionLookup Lookup(string name)
            => set.GetLookup(schema.Types.GetType<FusionObjectTypeDefinition>(name));

        // assert
        Assert.Same(Lookup("Article"), Lookup("Book"));
        Assert.Equal(["id", "title"], Lookup("Article").TryGetChild("detail")!.ResponseNames.ToArray());
        Assert.Equal(["id"], Lookup("Image").TryGetChild("detail")!.ResponseNames.ToArray());
        Assert.Equal(
            ["id", "title", "duration"],
            Lookup("Video").TryGetChild("detail")!.ResponseNames.ToArray());
    }

    [Fact]
    public void TryGetChild_Should_MergeAllMatches_When_MoreThan64InterfacesSelectTheSameField()
    {
        // arrange
        var names = Enumerable.Range(0, 70).Select(i => $"Feature{i}").ToArray();
        var interfaces = names.Select(name => $"interface {name} {{ detail: Detail }}");
        var schema = ComposeSchema(
            $$"""
            # name: test
            type Query { content: Content }
            interface Content { detail: Detail }
            {{string.Join("\n", interfaces)}}
            type Article implements Content & {{string.Join(" & ", names)}} { detail: Detail }
            type Video implements Content & Feature69 { detail: Detail }
            type Detail { title: String }
            """);
        var fragments = names.Select(name => $"... on {name} {{ detail {{ {name}: title }} }}");
        var selectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Syntax.ParseSelectionSet($"{{ {string.Join(" ", fragments)} }}"),
            schema);
        var article = schema.Types.GetType<FusionObjectTypeDefinition>("Article");
        var video = schema.Types.GetType<FusionObjectTypeDefinition>("Video");

        // act
        var articleFields = selectionSet.TryGetChild("detail", article);
        var videoFields = selectionSet.TryGetChild("detail", video);

        // assert
        Assert.Equal(names, articleFields!.ResponseNames.ToArray());
        Assert.Equal(["Feature69"], videoFields!.ResponseNames.ToArray());
    }

    [Fact]
    public void TryGetChild_Should_PreserveSelectionOrder_When_ConcreteAndAbstractFragmentsMix()
    {
        // arrange
        var schema = ComposeSchema(ContentSchema);
        var selectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Syntax.ParseSelectionSet(
                """
                {
                  ... on Content { detail { id } }
                  ... on Video { detail { duration } }
                  ... on Content { detail { title } }
                }
                """),
            schema);
        var article = schema.Types.GetType<FusionObjectTypeDefinition>("Article");
        var video = schema.Types.GetType<FusionObjectTypeDefinition>("Video");

        // act
        var articleFields = selectionSet.TryGetChild("detail", article);
        var videoFields = selectionSet.TryGetChild("detail", video);

        // assert
        Assert.Equal(["id", "title"], articleFields!.ResponseNames.ToArray());
        Assert.Equal(["id", "duration", "title"], videoFields!.ResponseNames.ToArray());
    }

    [Fact]
    public void TryMapResponseName_Should_UseMatchingAlias_When_FragmentsShareResponseName()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query { content: Content }
            interface Content { id: ID! }
            type Article implements Content { id: ID! title: String }
            type Video implements Content { id: ID! caption: String }
            """);
        var selectionSet = ResultSelectionSet.CreateFromPlan(
            Utf8GraphQLParser.Syntax.ParseSelectionSet(
                """
                {
                  ... on Article { first: title @fusion__responseName(name: "value") }
                  ... on Video { second: caption @fusion__responseName(name: "value") }
                }
                """),
            schema);
        var video = schema.Types.GetType<FusionObjectTypeDefinition>("Video");

        // act
        var found = selectionSet.GetLookup(video).TryMapResponseName("value", out var mapping);

        // assert
        Assert.True(found);
        Assert.Equal("second", mapping.SourceResponseName);
    }

    [Fact]
    public void TryMapSourceResponseName_Should_UseOnlyApplicableAliases_When_FragmentsOverlap()
    {
        // arrange
        var schema = ComposeSchema(ContentSchema);
        var set = ResultSelectionSet.CreateFromPlan(
            Utf8GraphQLParser.Syntax.ParseSelectionSet(
                """
                {
                  ... on Content { first: detail @fusion__responseName(name: "shared") { id } }
                  ... on Article { second: detail @fusion__responseName(name: "article") { title } }
                  ... on Video { second: detail @fusion__responseName(name: "video") { duration } }
                }
                """),
            schema);
        var video = schema.Types.GetType<FusionObjectTypeDefinition>("Video");
        using var arena = new MemoryArena();
        var json = """{"first": {}, "second": {}}"""u8.ToArray();
        using var document = SourceResultDocument.Parse(arena, json, json.Length);

        // act
        var lookup = set.GetLookup(video);
        var names = new List<string>();
        foreach (var property in document.Root.EnumerateObject())
        {
            if (lookup.TryMapSourceResponseName(property, out var mapping))
            {
                names.Add(mapping.ResponseName);
            }
        }

        // assert
        Assert.Equal(["shared", "video"], names);
    }

    [Fact]
    public void GetLookup_Should_IncludeInaccessibleMembers_When_NestedInsideUnionFragment()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query { content: Content }
            union Content = Article | Draft
            type Article { detail: Detail }
            type Draft @inaccessible { detail: Detail }
            type Detail { title: String }
            """);
        var selectionSet = ResultSelectionSet.CreateFromPlan(
            Utf8GraphQLParser.Syntax.ParseSelectionSet(
                """
                {
                  ... on Content {
                    ... on Draft {
                      first: detail @fusion__responseName(name: "value") { title }
                    }
                  }
                }
                """),
            schema);
        var article = schema.Types.GetType<FusionObjectTypeDefinition>("Article");
        var draft = schema.Types.GetType<FusionObjectTypeDefinition>("Draft");

        // act
        var articleLookup = selectionSet.GetLookup(article);
        var draftLookup = selectionSet.GetLookup(draft);

        // assert
        Assert.Null(articleLookup.TryGetChild("value"));
        Assert.False(articleLookup.HasSourceResponseNameMappings);
        Assert.Equal(["title"], draftLookup.TryGetChild("value")!.ResponseNames.ToArray());
        Assert.True(draftLookup.TryMapResponseName("value", out var mapping));
        Assert.Equal("first", mapping.SourceResponseName);
    }

    [Fact]
    public void GetLookup_Should_MergeNestedFieldsInOrder_When_FragmentPrecedesDirectField()
    {
        // arrange
        var schema = ComposeSchema(ContentSchema);
        var set = ResultSelectionSet.Create(
            Utf8GraphQLParser.Syntax.ParseSelectionSet(
                """
                {
                  ... on Article { detail { nested { title } } }
                  detail { nested { id } }
                  ... { detail { nested { duration } } }
                }
                """),
            schema);
        var article = schema.Types.GetType<FusionObjectTypeDefinition>("Article");
        var video = schema.Types.GetType<FusionObjectTypeDefinition>("Video");

        // act
        var articleDetail = set.GetLookup(article).TryGetChild("detail");
        var videoDetail = set.GetLookup(video).TryGetChild("detail");

        // assert
        Assert.Equal(
            ["title", "id", "duration"],
            articleDetail!.TryGetChild("nested")!.ResponseNames.ToArray());
        Assert.Equal(["id", "duration"], videoDetail!.TryGetChild("nested")!.ResponseNames.ToArray());
    }
}
