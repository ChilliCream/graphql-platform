using System.Collections;

namespace HotChocolate.Language.SyntaxTree;

public sealed class FieldNodeTests
{
    [Fact]
    public void Equals_With_Same_Location()
    {
        // arrange
        var a = new FieldNode(
            new Location(1, 1, 1, 1),
            new("aa"),
            new("cc"),
            new List<DirectiveNode>(0),
            new List<ArgumentNode>(0),
            null);
        var b = new FieldNode(
            new Location(1, 1, 1, 1),
            new("aa"),
            new("cc"),
            new List<DirectiveNode>(0),
            new List<ArgumentNode>(0),
            null);
        var c = new FieldNode(
            new Location(1, 1, 1, 1),
            new("aa"),
            new("dd"),
            new List<DirectiveNode>(0),
            new List<ArgumentNode>(0),
            null);

        // act
        var abResult = SyntaxComparer.BySyntax.Equals(a, b);
        var aaResult = SyntaxComparer.BySyntax.Equals(a, a);
        var acResult = SyntaxComparer.BySyntax.Equals(a, c);
        var aNullResult = SyntaxComparer.BySyntax.Equals(a, null);

        // assert
        Assert.True(abResult);
        Assert.True(aaResult);
        Assert.False(acResult);
        Assert.False(aNullResult);
    }

    [Fact]
    public void Equals_With_Different_Location()
    {
        // arrange
        var a = new FieldNode(
            new Location(1, 1, 1, 1),
            new("aa"),
            new("cc"),
            new List<DirectiveNode>(0),
            new List<ArgumentNode>(0),
            null);
        var b = new FieldNode(
            new Location(2, 2, 2, 2),
            new("aa"),
            new("cc"),
            new List<DirectiveNode>(0),
            new List<ArgumentNode>(0),
            null);
        var c = new FieldNode(
            new Location(3, 3, 3, 3),
            new("aa"),
            new("dd"),
            new List<DirectiveNode>(0),
            new List<ArgumentNode>(0),
            null);

        // act
        var abResult = SyntaxComparer.BySyntax.Equals(a, b);
        var aaResult = SyntaxComparer.BySyntax.Equals(a, a);
        var acResult = SyntaxComparer.BySyntax.Equals(a, c);
        var aNullResult = SyntaxComparer.BySyntax.Equals(a, null);

        // assert
        Assert.True(abResult);
        Assert.True(aaResult);
        Assert.False(acResult);
        Assert.False(aNullResult);
    }

    [Fact]
    public void GetHashCode_With_Location()
    {
        // arrange
        var a = new FieldNode(
            new Location(1, 1, 1, 1),
            new("aa"),
            new("cc"),
            new List<DirectiveNode>(0),
            new List<ArgumentNode>(0),
            null);
        var b = new FieldNode(
            new Location(2, 2, 2, 2),
            new("aa"),
            new("cc"),
            new List<DirectiveNode>(0),
            new List<ArgumentNode>(0),
            null);
        var c = new FieldNode(
            new Location(1, 1, 1, 1),
            new("aa"),
            new("dd"),
            new List<DirectiveNode>(0),
            new List<ArgumentNode>(0),
            null);
        var d = new FieldNode(
            new Location(2, 2, 2, 2),
            new("aa"),
            new("dd"),
            new List<DirectiveNode>(0),
            new List<ArgumentNode>(0),
            null);

        // act
        var aHash = SyntaxComparer.BySyntax.GetHashCode(a);
        var bHash = SyntaxComparer.BySyntax.GetHashCode(b);
        var cHash = SyntaxComparer.BySyntax.GetHashCode(c);
        var dHash = SyntaxComparer.BySyntax.GetHashCode(d);

        // assert
        Assert.Equal(aHash, bHash);
        Assert.NotEqual(aHash, cHash);
        Assert.Equal(cHash, dHash);
        Assert.NotEqual(aHash, dHash);
    }

    [Fact]
    public void GetHashCode_Should_ReadArgumentItemsOnce_When_HashedTwice()
    {
        // arrange
        var items = new CountingList(
            [
                new IntValueNode(1),
                new IntValueNode(2),
                new IntValueNode(3)
            ]);
        var node = CreateFieldWithListArgument(new ListValueNode(null, items));
        var equalNode = CreateFieldWithListArgument(
            new ListValueNode(
                new IntValueNode(1),
                new IntValueNode(2),
                new IntValueNode(3)));

        // act
        var firstHash = SyntaxComparer.BySyntax.GetHashCode(node);
        var readsAfterFirstHash = items.Reads;
        var secondHash = SyntaxComparer.BySyntax.GetHashCode(node);

        // assert
        Assert.Equal(readsAfterFirstHash, items.Reads);
        Assert.Equal(firstHash, secondHash);
        Assert.Equal(SyntaxComparer.BySyntax.GetHashCode(equalNode), firstHash);
    }

    [Fact]
    public void GetHashCode_Should_ReturnSameValue_When_HashedFromManyThreads()
    {
        // arrange
        const int threadCount = 8;
        var node = CreateFieldWithListArgument(
            new ListValueNode(new IntValueNode(1), new IntValueNode(2)));
        var equalNode = CreateFieldWithListArgument(
            new ListValueNode(new IntValueNode(1), new IntValueNode(2)));
        var hashes = new int[threadCount];

        // act
        Parallel.For(
            0,
            threadCount,
            new ParallelOptions { MaxDegreeOfParallelism = threadCount },
            i => hashes[i] = SyntaxComparer.BySyntax.GetHashCode(node));

        // assert
        var expected = SyntaxComparer.BySyntax.GetHashCode(equalNode);
        Assert.All(hashes, hash => Assert.Equal(expected, hash));
    }

    [Fact]
    public void GetHashCode_Should_HashNewArguments_When_NodeIsCreatedWithArguments()
    {
        // arrange
        var node = CreateFieldWithListArgument(new ListValueNode(new IntValueNode(1)));
        IReadOnlyList<ArgumentNode> newArguments =
        [
            new ArgumentNode("ids", new ListValueNode(new IntValueNode(2)))
        ];
        var equalNode = CreateFieldWithListArgument(new ListValueNode(new IntValueNode(2)));

        // act
        var firstHash = SyntaxComparer.BySyntax.GetHashCode(node);
        var newHash = SyntaxComparer.BySyntax.GetHashCode(node.WithArguments(newArguments));

        // assert
        Assert.Equal(SyntaxComparer.BySyntax.GetHashCode(equalNode), newHash);
        Assert.NotEqual(firstHash, newHash);
    }

    private static FieldNode CreateFieldWithListArgument(ListValueNode list)
        => new(
            null,
            new NameNode("field"),
            null,
            [],
            [new ArgumentNode("ids", list)],
            null);

    private sealed class CountingList(IReadOnlyList<IValueNode> items) : IReadOnlyList<IValueNode>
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
        {
            foreach (var item in items)
            {
                Reads++;
                yield return item;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
