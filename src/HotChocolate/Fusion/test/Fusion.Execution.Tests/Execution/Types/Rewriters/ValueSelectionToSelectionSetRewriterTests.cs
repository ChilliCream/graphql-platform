using HotChocolate.Fusion.Language;
using HotChocolate.Language.Utilities;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Types.Rewriters;

public sealed class ValueSelectionToSelectionSetRewriterTests : FusionTestBase
{
    [Fact]
    public void Rewrite_Should_SelectReceiver_When_MapIsFunctionCall()
    {
        // arrange
        var map = new FieldSelectionMapParser("ids->first()").Parse();
        var (rewriter, type) = CreateDependencyRewriter();

        // act
        var selections = rewriter.Rewrite(map, type);

        // assert
        selections.Print().MatchInlineSnapshot(
            """
            {
                ids
            }
            """);
    }

    [Fact]
    public void Rewrite_Should_NestLambdaPaths_When_LambdaReadsElement()
    {
        // arrange
        var map = new FieldSelectionMapParser("items->filter(i => i.status->eq(\"A\"))").Parse();
        var (rewriter, type) = CreateDependencyRewriter();

        // act
        var selections = rewriter.Rewrite(map, type);

        // assert
        selections.Print().MatchInlineSnapshot(
            """
            {
                items {
                    status
                }
            }
            """);
    }

    [Theory]
    [InlineData("items->first().id")]
    [InlineData("items->first().{ id }")]
    [InlineData("items->filter(i => i.id->eq(\"A\"))[id]")]
    public void Rewrite_Should_NestContinuation_When_CallIsFollowedBySelection(string text)
    {
        // arrange
        var map = new FieldSelectionMapParser(text).Parse();
        var (rewriter, type) = CreateDependencyRewriter();

        // act
        var selections = rewriter.Rewrite(map, type);

        // assert
        selections.Print().MatchInlineSnapshot(
            """
            {
                items {
                    id
                }
            }
            """);
    }

    [Theory]
    [InlineData("items->size()", "items->first().id")]
    [InlineData("items->first().id", "items->size()")]
    public void Rewrite_Should_MergeReceiverAndContinuation_When_MapsShareAField(
        string first,
        string second)
    {
        // arrange
        var maps = new[]
        {
            new FieldSelectionMapParser(first).Parse(),
            new FieldSelectionMapParser(second).Parse()
        };
        var (rewriter, type) = CreateDependencyRewriter();

        // act
        var selections = rewriter.Rewrite(maps, type);

        // assert
        selections.Print().MatchInlineSnapshot(
            """
            {
                items {
                    id
                }
            }
            """);
    }

    [Fact]
    public void Rewrite_Should_UnionBothSides_When_MapUsesFallback()
    {
        // arrange
        var map = new FieldSelectionMapParser("ids->first() ?? locale").Parse();
        var (rewriter, type) = CreateDependencyRewriter();

        // act
        var selections = rewriter.Rewrite(map, type);

        // assert
        selections.Print().MatchInlineSnapshot(
            """
            {
                ids
                locale
            }
            """);
    }

    [Theory]
    [InlineData("$(\"en\")")]
    [InlineData("$context.locale->lower()")]
    public void Rewrite_Should_SelectNothing_When_MapIsFixedValueOrRouterContext(string text)
    {
        // arrange
        var map = new FieldSelectionMapParser(text).Parse();
        var (rewriter, type) = CreateDependencyRewriter();

        // act
        var selections = rewriter.Rewrite(map, type);

        // assert
        Assert.Empty(selections.Selections);
    }

    [Fact]
    public void Rewrite_Should_KeepFreeLambdaPathsAtTheParent_When_LambdaReadsBothRoots()
    {
        // arrange
        var receiver = new FieldSelectionMapParser("items").Parse();
        var body = new FieldSelectionMapParser("i.status ?? locale").Parse();
        var map = new FunctionCallNode(receiver, new NameNode("filter"), [new LambdaNode(new NameNode("i"), body)]);
        var (rewriter, type) = CreateDependencyRewriter();

        // act
        var selections = rewriter.Rewrite(map, type);

        // assert
        selections.Print().MatchInlineSnapshot(
            """
            {
                items {
                    status
                }
                locale
            }
            """);
    }

    [Fact]
    public void RewriteContextPaths_Should_CollectOnlyParentContext_When_CallHasNestedContextArguments()
    {
        // arrange
        var map = new FieldSelectionMapParser(
            "items->filter(i => i.status->eq($tenant.locale)) ?? $context.locale").Parse();

        // act
        var contexts = ValueSelectionToSelectionSetRewriter.RewriteContextPaths([map]);

        // assert
        var context = Assert.Single(contexts);
        Assert.Equal("tenant", context.Key);
        context.Value.Print().MatchInlineSnapshot(
            """
            {
                locale
            }
            """);
    }

    private static (ValueSelectionToSelectionSetRewriter Rewriter, ITypeDefinition Type)
        CreateDependencyRewriter()
    {
        var schema = ComposeSchema(
            """
            type Query {
                ids: [ID!]!
                items: [Item!]!
                i: Item
                locale: String
            }

            type Item {
                id: ID!
                status: String!
            }
            """);
        return (new ValueSelectionToSelectionSetRewriter(schema), schema.Types["Query"]);
    }
}
