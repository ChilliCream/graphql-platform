using HotChocolate.Fusion.Rewriters;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Types.Rewriters;

public class MixedFieldSelectionMergeTests : FusionTestBase
{
    [Theory]
    [InlineData("{ reviews { nodes { id } } }", "{ reviews }")]
    [InlineData("{ reviews }", "{ reviews { nodes { id } } }")]
    public void Merge_Should_KeepSubselections_When_OnlyOneFieldHasChildren(
        string first,
        string second)
    {
        // arrange
        var schema = CreateSchema();
        var rewriter = new MergeSelectionSetRewriter(schema);
        var selectionSets = new[] { Parse(first), Parse(second) };

        // act
        var rewritten = rewriter.Merge(selectionSets, schema.Types["Product"]);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
                reviews {
                    nodes {
                        id
                    }
                }
            }
            """);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Merge_Should_KeepAllSubselectionsInOrder_When_FieldsHaveDisjointChildren(
        bool includeBareField)
    {
        // arrange
        var schema = CreateSchema();
        var rewriter = new MergeSelectionSetRewriter(schema);
        var first = Parse("{ name reviews { nodes { body id id } } }");
        var last = Parse("{ reviews { nodes { stars } } price }");
        SelectionSetNode[] selectionSets = includeBareField
            ? [first, Parse("{ reviews }"), last]
            : [first, last];

        // act
        var rewritten = rewriter.Merge(selectionSets, schema.Types["Product"]);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
                name
                reviews {
                    nodes {
                        body
                        id
                        stars
                    }
                }
                price
            }
            """);
    }

    [Fact]
    public void Merge_Should_KeepFieldsBare_When_NoFieldHasChildren()
    {
        // arrange
        var schema = CreateSchema();
        var rewriter = new MergeSelectionSetRewriter(schema);
        var first = Parse("{ reviews }");
        var second = Parse("{ reviews }");
        var observer = new FieldMergeObserver();

        // act
        var rewritten = rewriter.Merge([first, second], schema.Types["Product"], observer);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
                reviews
            }
            """);
        Assert.Empty(observer.Groups);
        var (source, target) = Assert.Single(observer.Pairs);
        Assert.Same(first.Selections[0], source);
        Assert.Same(source, target);
    }

    [Fact]
    public void Merge_Should_KeepFieldsSeparate_When_ArgumentsOrDirectivesDiffer()
    {
        // arrange
        var schema = CreateSchema();
        var rewriter = new MergeSelectionSetRewriter(schema);
        var first = Parse("{ reviews(first: 1) reviews(first: 2) @include(if: $include) }");
        var second = Parse("{ reviews(first: 2) { nodes { body } } }");
        var third = Parse("{ reviews(first: 2) @include(if: $include) { nodes { id } } }");

        // act
        var rewritten = rewriter.Merge([first, second, third], schema.Types["Product"]);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
                reviews(first: 1)
                reviews(first: 2) @include(if: $include) {
                    nodes {
                        id
                    }
                }
                reviews(first: 2) {
                    nodes {
                        body
                    }
                }
            }
            """);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Merge_Should_LinkSelectedContributors_When_NotifyingObserver(bool includeBareFirst)
    {
        // arrange
        var schema = CreateSchema();
        var rewriter = new MergeSelectionSetRewriter(schema);
        var first = Parse("{ reviews { nodes { id } } }");
        var second = Parse("{ reviews { nodes { body } } }");
        var firstField = (FieldNode)first.Selections[0];
        var secondField = (FieldNode)second.Selections[0];
        SelectionSetNode[] selectionSets = includeBareFirst
            ? [Parse("{ reviews }"), first, second]
            : [first, second];
        var observer = new FieldMergeObserver();

        // act
        var rewritten = rewriter.Merge(selectionSets, schema.Types["Product"], observer);

        // assert
        var group = Assert.Single(observer.Groups, g => g[0].Name.Value == "reviews");
        Assert.Equal([firstField, secondField], group);
        var pairs = observer.Pairs.Where(p => p.Source.Name.Value == "reviews").ToArray();
        Assert.Equal(
            [(firstField, pairs[0].Target), (pairs[0].Target, (FieldNode)rewritten.Selections[0])],
            pairs);
    }

    private static FusionSchemaDefinition CreateSchema()
        => ComposeSchema(
            """
            type Query { product: Product }
            type Product { name: String reviews(first: Int): ReviewConnection price: Int }
            type ReviewConnection { nodes: [Review] }
            type Review { id: ID body: String stars: Int }
            """);

    private static SelectionSetNode Parse(string text)
        => Utf8GraphQLParser.Syntax.ParseSelectionSet(text);

    private sealed class FieldMergeObserver : ISelectionSetMergeObserver
    {
        public List<FieldNode[]> Groups { get; } = [];

        public List<(FieldNode Source, FieldNode Target)> Pairs { get; } = [];

        public void OnMerge(IEnumerable<FieldNode> fields)
        {
            var group = fields.ToArray();
            if (group.Length == 0 || group.Any(f => f.SelectionSet is null))
            {
                throw new InvalidOperationException("Expected a nonempty group of fields with subselections.");
            }

            Groups.Add(group);
        }

        public void OnMerge(FieldNode field1, FieldNode field2) => Pairs.Add((field1, field2));

        public void OnMerge(InlineFragmentNode inlineFragment1, InlineFragmentNode inlineFragment2) { }

        public void OnMerge(SelectionSetNode selectionSet1, SelectionSetNode selectionSet2) { }

        public void OnMerge(IEnumerable<SelectionSetNode> selectionSets) { }
    }
}
