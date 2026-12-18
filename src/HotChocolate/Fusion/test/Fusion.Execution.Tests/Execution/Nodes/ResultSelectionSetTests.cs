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
        type Detail { id: ID! title: String duration: Int }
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
        var found = selectionSet.TryMapResponseName("value", video, out var mapping);

        // assert
        Assert.True(found);
        Assert.Equal("second", mapping.SourceResponseName);
    }

    [Fact]
    public void TryGetSelection_Should_NotMatchOtherTypes_When_FragmentTypeIsInaccessible()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query { content: Content }
            interface Content { id: ID! }
            type Article implements Content { id: ID! title: String }
            type Draft implements Content @inaccessible { id: ID! title: String }
            """);
        var selectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Syntax.ParseSelectionSet("{ ... on Draft { title } }"),
            schema);
        var article = schema.Types.GetType<FusionObjectTypeDefinition>("Article");
        var draft = schema.Types.GetType<FusionObjectTypeDefinition>("Draft");

        // act
        var selectedForArticle = selectionSet.TryGetSelection("title", article, out _);
        var selectedForDraft = selectionSet.TryGetSelection("title", draft, out _);

        // assert
        Assert.False(selectedForArticle);
        Assert.True(selectedForDraft);
    }
}
