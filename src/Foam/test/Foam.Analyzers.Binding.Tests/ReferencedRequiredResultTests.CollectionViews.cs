namespace Foam.Analyzers.Tests;

public sealed partial class ReferencedRequiredResultTests
{
    [Theory]
    [InlineData("new PageLookup()", true)]
    [InlineData("new ListLookup()", false)]
    [InlineData("new ForwardPage()", true)]
    [InlineData("new ForwardList()", false)]
    public void Link_Should_UseTheDeclaredLookupType_When_AReferencedResultHasACollectionView(
        string lookup,
        bool uncheckedResult)
    {
        // arrange
        var library = Library(
            """
            public sealed class Page<T> : System.Collections.Generic.List<T>
            {
                public required T Extra { get; init; }
            }

            [Step]
            public sealed partial record PageLookup
            {
                [return: Requires<Authorized>]
                private Page<Item> Execute() => new() { Extra = new Item(1) };
            }

            [Step]
            public sealed partial record ListLookup
            {
                [return: Requires<Authorized>]
                private System.Collections.Generic.List<Item> Execute() => [new Item(1)];
            }

            [Step]
            public sealed partial record ForwardPage
            {
                [return: Requires<Authorized>]
                private IStep<Page<Item>> Execute() => new PageLookup();
            }

            [Step]
            public sealed partial record ForwardList
            {
                [return: Requires<Authorized>]
                private IStep<System.Collections.Generic.List<Item>> Execute() => new ListLookup();
            }
            """);
        var test = Caller(
            Reference(library, metadata: true),
            "from all in "
                + lookup
                + " let l = (System.Collections.Generic.IReadOnlyList<Item>)all"
                + " from _ in ForEach(l, item => Items.Check(item)) select new Item(Id)");

        // act
        var run = test.Run();

        // assert
        if (uncheckedResult)
        {
            AssertRequiredResult(run, "Authorized");
        }
        else
        {
            run.AssertValid();
        }
    }
}
