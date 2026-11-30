using System.Collections;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Execution.Processing;

public class VariableRewriterTests
{
    [Fact]
    public void Rewrite_Should_Throw_When_RepeatsExceedDefaultLimit()
    {
        // arrange
        var type = ParseStringType("[[String!]!]!");
        var values = Enumerable.Range(0, 100_000).Select(i => $"v{i}").ToList();
        var items = values.Select(v => (IValueNode)new StringValueNode(v)).ToList();
        var variableValues = CreateVariableValues(values, new ListValueNode(items));
        var node = new ListValueNode(new VariableNode("t"), new VariableNode("t")); // [$t $t]

        // act
        void Action() => VariableRewriter.Rewrite(node, type, defaultValue: null, variableValues);

        // assert
        var exception = Assert.Throws<GraphQLException>(Action);
        var error = Assert.Single(exception.Errors);
        Assert.Equal("HC0144", error.Code);
        Assert.Equal(
            "The repeated variable references of an argument exceed the maximum allowed number "
            + "of 100,000 value nodes.",
            error.Message);
    }

    [Fact]
    public void Rewrite_Should_StopCounting_When_BudgetIsExhausted()
    {
        // arrange
        var type = ParseStringType("[[String!]!]!");
        var values = Enumerable.Range(0, 1_000).Select(i => $"v{i}").ToList();
        var counting = new CountingList(
            values.Select(v => (IValueNode)new StringValueNode(v)).ToList());
        var variableValues = CreateVariableValues(values, new ListValueNode(counting));
        var node = new ListValueNode( // [$t $t … $t]
            Enumerable
                .Range(0, 20)
                .Select(_ => (IValueNode)new VariableNode("t"))
                .ToList());

        // act
        void Action() => VariableRewriter.Rewrite(
            node,
            type,
            defaultValue: null,
            variableValues,
            maxAllowedRepeatedVariableNodes: 100);

        // assert
        Assert.Throws<GraphQLException>(Action);
        Assert.InRange(counting.Reads, 100, 101);
    }

    [Fact]
    public void Rewrite_Should_RefuseSecondReference_When_LimitIsZero()
    {
        // arrange
        var type = ParseStringType("[[String!]!]!");
        var variableValues = CreateVariableValues(
            ["a"],
            new ListValueNode(new StringValueNode("a")));
        var single = new ListValueNode(new VariableNode("t")); // [$t]
        var twice = new ListValueNode(new VariableNode("t"), new VariableNode("t")); // [$t $t]

        // act
        var rewritten = VariableRewriter.Rewrite(
            single,
            type,
            defaultValue: null,
            variableValues,
            maxAllowedRepeatedVariableNodes: 0);
        void Action() => VariableRewriter.Rewrite(
            twice,
            type,
            defaultValue: null,
            variableValues,
            maxAllowedRepeatedVariableNodes: 0);

        // assert
        var list = Assert.IsType<ListValueNode>(rewritten);
        Assert.Single(list.Items);
        Assert.Throws<GraphQLException>(Action);
    }

    [Fact]
    public void Rewrite_Should_ReturnNulls_When_RepeatedVariableIsUnset()
    {
        // arrange
        var type = ParseStringType("[[String!]]");
        var variableValues = VariableValueCollection.Empty;
        var node = new ListValueNode(new VariableNode("t"), new VariableNode("t")); // [$t $t]

        // act
        var rewritten = VariableRewriter.Rewrite(
            node,
            type,
            defaultValue: null,
            variableValues,
            maxAllowedRepeatedVariableNodes: 0);

        // assert
        var list = Assert.IsType<ListValueNode>(rewritten);
        Assert.Collection(
            list.Items,
            item => Assert.IsType<NullValueNode>(item),
            item => Assert.IsType<NullValueNode>(item));
    }

    [Fact]
    public void Rewrite_Should_Throw_When_AnyVariableWithObjectValueIsRepeated()
    {
        // arrange
        var any = new AnyType();
        var type = new ListType(any);
        var value = new ObjectValueNode(new ObjectFieldNode("name", new StringValueNode("x")));
        var variableValues = new VariableValueCollection(
            new Dictionary<string, VariableValueOrLiteral>
            {
                ["a"] = new VariableValueOrLiteral(
                    any,
                    new Dictionary<string, object?> { ["name"] = "x" },
                    value)
            });
        var node = new ListValueNode(new VariableNode("a"), new VariableNode("a")); // [$a $a]

        // act
        void Action() => VariableRewriter.Rewrite(
            node,
            type,
            defaultValue: null,
            variableValues,
            maxAllowedRepeatedVariableNodes: 0);

        // assert
        var exception = Assert.Throws<GraphQLException>(Action);
        var error = Assert.Single(exception.Errors);
        Assert.Equal("HC0144", error.Code);
    }

    private static VariableValueCollection CreateVariableValues(
        List<string> runtimeValue,
        IValueNode valueLiteral)
        => new(
            new Dictionary<string, VariableValueOrLiteral>
            {
                ["t"] = new VariableValueOrLiteral(
                    new ListType(new NonNullType(new StringType())),
                    runtimeValue,
                    valueLiteral)
            });

    private static IType ParseStringType(string typeSyntax)
        => Utf8GraphQLParser.Syntax.ParseTypeReference(typeSyntax).ToType(new StringType());

    private sealed class CountingList(List<IValueNode> items) : IReadOnlyList<IValueNode>
    {
        public int Reads { get; private set; }

        public int Count => items.Count;

        public IValueNode this[int index]
        {
            get
            {
                Reads++;
                return items[index];
            }
        }

        public IEnumerator<IValueNode> GetEnumerator()
            => items.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator()
            => GetEnumerator();
    }
}
