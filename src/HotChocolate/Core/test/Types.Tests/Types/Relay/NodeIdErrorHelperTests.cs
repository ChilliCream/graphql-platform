namespace HotChocolate.Types.Relay;

public class NodeIdErrorHelperTests
{
    [Fact]
    public void ShortenReportedValues_Should_ReturnJoinedValues_When_JoinedValuesAreShort()
    {
        // act
        var reported = NodeIdErrorHelper.ShortenReportedValues(["a", "b"]);

        // assert
        Assert.Equal("a, b", reported);
    }

    [Fact]
    public void ShortenReportedValues_Should_ReportFirst128Characters_When_JoinedValuesAreLonger()
    {
        // arrange
        var value = new string('a', 60);

        // act
        var reported = NodeIdErrorHelper.ShortenReportedValues([value, value, value]);

        // assert
        Assert.Equal(value + ", " + value + ", " + new string('a', 4) + "...", reported);
    }

    [Fact]
    public void ShortenReportedValues_Should_StartWithSeparator_When_FirstValueIsNull()
    {
        // act
        var reported = NodeIdErrorHelper.ShortenReportedValues([null, "b"]);

        // assert
        Assert.Equal(", b", reported);
    }

    [Fact]
    public void ShortenReportedValues_Should_StartWithSeparator_When_FirstValueIsEmpty()
    {
        // act
        var reported = NodeIdErrorHelper.ShortenReportedValues(["", "b"]);

        // assert
        Assert.Equal(", b", reported);
    }

    [Fact]
    public void ShortenReportedValues_Should_ReportFirst128Characters_When_ValueIsLonger()
    {
        // act
        var reported = NodeIdErrorHelper.ShortenReportedValues(
            ["a", new string('b', 200), "c"]);

        // assert
        Assert.Equal("a, " + new string('b', 125) + "...", reported);
    }

    [Fact]
    public void ShortenReportedValues_Should_KeepSurrogatePairWhole_When_ValuesAreShortened()
    {
        // act
        var reported = NodeIdErrorHelper.ShortenReportedValues(
            ["a", new string('b', 124) + "\U0001F600c"]);

        // assert
        Assert.Equal("a, " + new string('b', 124) + "...", reported);
    }
}
