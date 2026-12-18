namespace HotChocolate.Types.Relay;

public sealed class NodeIdMissingSerializerExceptionTests
{
    [Fact]
    public void Constructor_Should_ReportFirst128TypeNameCharacters_When_TypeNameIsLonger()
    {
        // act
        var exception = new NodeIdMissingSerializerException(new string('a', 200));

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(
            "No serializer registered for type `" + new string('a', 128) + "...`.",
            error.Message);
        Assert.Equal(new string('a', 128) + "...", error.Extensions!["typeName"]);
    }
}
