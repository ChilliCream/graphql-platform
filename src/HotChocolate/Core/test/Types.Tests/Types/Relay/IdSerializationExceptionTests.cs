using System.Buffers;

namespace HotChocolate.Types.Relay;

public class IdSerializationExceptionTests
{
    [Fact]
    public void Constructor_Should_ReportWholeValue_When_ValueHas128Characters()
    {
        // arrange
        var id = new string('a', 128);

        // act
        var exception = new IdSerializationException(
            "Unable to decode the id string.",
            OperationStatus.InvalidData,
            id);

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(id, error.Extensions!["originalValue"]);
    }

    [Fact]
    public void Constructor_Should_ReportFirst128Characters_When_ValueIsLonger()
    {
        // act
        var exception = new IdSerializationException(
            "Unable to decode the id string.",
            OperationStatus.InvalidData,
            new string('a', 129));

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(new string('a', 128) + "...", error.Extensions!["originalValue"]);
    }

    [Fact]
    public void Constructor_Should_KeepSurrogatePairWhole_When_ValueIsShortened()
    {
        // act
        var exception = new IdSerializationException(
            "Unable to decode the id string.",
            OperationStatus.InvalidData,
            new string('a', 127) + "\U0001F600b");

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(new string('a', 127) + "...", error.Extensions!["originalValue"]);
    }
}
