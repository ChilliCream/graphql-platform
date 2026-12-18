using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Nodes;

public sealed class ResultSelectionSetTests : FusionTestBase
{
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
