namespace HotChocolate.Execution.Relay;

public sealed class NodeIdInvalidFormatExceptionTests
{
    [Fact]
    public void Constructor_Should_ReportWholeValue_When_ValueHas128Characters()
    {
        // arrange
        var id = new string('a', 128);

        // act
        var exception = new NodeIdInvalidFormatException(id);

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(id, error.Extensions!["originalValue"]);
    }

    [Fact]
    public void Constructor_Should_ReportFirst128Characters_When_ValueIsLonger()
    {
        // act
        var exception = new NodeIdInvalidFormatException(new string('a', 129));

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(new string('a', 128) + "...", error.Extensions!["originalValue"]);
    }

    [Fact]
    public void Constructor_Should_KeepSurrogatePairWhole_When_ValueIsShortened()
    {
        // act
        var exception = new NodeIdInvalidFormatException(new string('a', 127) + "\U0001F600b");

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(new string('a', 127) + "...", error.Extensions!["originalValue"]);
    }
}
