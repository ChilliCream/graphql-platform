namespace HotChocolate.Types.Relay;

public class NodeIdTypeMismatchExceptionTests
{
    [Fact]
    public void Constructor_Should_ReportFirst128TypeNameCharacters_When_TypeNameIsLonger()
    {
        // act
        var exception = new NodeIdTypeMismatchException(new string('a', 200), "Book");

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(
            "The node id type name `" + new string('a', 128) + "...` does not match the expected type name `Book`.",
            error.Message);
        Assert.Equal(new string('a', 128) + "...", error.Extensions!["typeName"]);
        Assert.Equal("Book", error.Extensions!["expectedTypeName"]);
    }
}
