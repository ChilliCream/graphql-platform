using System.Collections;

namespace HotChocolate.Language.SyntaxTree;

public sealed class ListValueNodeTests
{
    [Fact]
    public void Equals_With_Same_Location()
    {
        var a = new ListValueNode(
            TestLocations.Location1,
            new StringValueNode("Abc"));
        var b = new ListValueNode(
            TestLocations.Location1,
            new StringValueNode("Abc"));
        var c = new ListValueNode(
            TestLocations.Location1,
            new StringValueNode("Def"));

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
        var a = new ListValueNode(
            TestLocations.Location1,
            new StringValueNode("Abc"));
        var b = new ListValueNode(
            TestLocations.Location2,
            new StringValueNode("Abc"));
        var c = new ListValueNode(
            TestLocations.Location1,
            new StringValueNode("Def"));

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
        var a = new ListValueNode(
            TestLocations.Location1,
            new StringValueNode("Abc"));
        var b = new ListValueNode(
            TestLocations.Location1,
            new StringValueNode("Abc"));
        var c = new ListValueNode(
            TestLocations.Location1,
            new StringValueNode("Def"));
        var d = new ListValueNode(
            TestLocations.Location2,
            new StringValueNode("Def"));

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
    public void GetHashCode_Should_ReadItemsOnce_When_HashedTwice()
    {
        // arrange
        var items = new CountingList(
            [
                new IntValueNode(1),
                new IntValueNode(2),
                new IntValueNode(3)
            ]);
        var node = new ListValueNode(null, items);
        var equalNode = new ListValueNode(
            new IntValueNode(1),
            new IntValueNode(2),
            new IntValueNode(3));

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
    public void GetHashCode_Should_ReturnSameValue_When_HashedWithEitherComparer()
    {
        // arrange
        var a = new ListValueNode(new IntValueNode(1), new IntValueNode(2));
        var b = new ListValueNode(new IntValueNode(1), new IntValueNode(2));

        // act
        // b is hashed by the comparers in the opposite order to a
        var aBySyntax = SyntaxComparer.BySyntax.GetHashCode(a);
        var aIgnoreDescriptions = SyntaxComparer.BySyntaxIgnoreDescriptions.GetHashCode(a);
        var bIgnoreDescriptions = SyntaxComparer.BySyntaxIgnoreDescriptions.GetHashCode(b);
        var bBySyntax = SyntaxComparer.BySyntax.GetHashCode(b);

        // assert
        Assert.Equal(aBySyntax, aIgnoreDescriptions);
        Assert.Equal(aBySyntax, bIgnoreDescriptions);
        Assert.Equal(aBySyntax, bBySyntax);
    }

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
