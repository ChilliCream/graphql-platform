namespace HotChocolate.Fusion.Transport.Http;

public sealed class GraphQLHttpRequestTests
{
    [Fact]
    public void Constructor_Should_ThrowArgumentException_When_QueryIsWhitespace()
    {
        // act
        var exception = Assert.Throws<ArgumentException>(
            static () => new GraphQLHttpRequest(query: " "));

        // assert
        Assert.Equal(
            "The provided GraphQL query is null or empty. (Parameter 'query')",
            exception.Message);
    }
}
