namespace HotChocolate.Fusion.Docs;

public sealed class FusionDocsTests
{
    [Fact]
    public void GetHeadingAnchors_Should_SkipLinesInFencedCodeBlocks()
    {
        // arrange
        const string markdown = """
            # Before the fence

            ```graphql
            # Source schema
            type Query {
              field: String
            }
            ```

            ## After the fence
            """;

        // act
        var anchors = FusionDocs.GetHeadingAnchors(markdown);

        // assert
        Assert.Equal(["before-the-fence", "after-the-fence"], anchors);
    }
}
