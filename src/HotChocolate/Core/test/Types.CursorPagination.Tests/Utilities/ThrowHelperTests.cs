namespace HotChocolate.Utilities;

public sealed class ThrowHelperTests
{
    [Fact]
    public void InvalidIndexCursor_Should_ReportWholeCursor_When_CursorHas32Characters()
    {
        // arrange
        var cursor = new string('a', 32);

        // act
        var exception = ThrowHelper.InvalidIndexCursor("after", cursor);

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(cursor, error.Extensions!["cursor"]);
    }

    [Fact]
    public void InvalidIndexCursor_Should_ReportFirst32Characters_When_CursorIsLonger()
    {
        // act
        var exception = ThrowHelper.InvalidIndexCursor("after", new string('a', 33));

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(new string('a', 32) + "...", error.Extensions!["cursor"]);
    }

    [Fact]
    public void InvalidIndexCursor_Should_KeepSurrogatePairWhole_When_CursorIsShortened()
    {
        // act
        var exception = ThrowHelper.InvalidIndexCursor(
            "after",
            new string('a', 31) + "\U0001F600b");

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(new string('a', 31) + "...", error.Extensions!["cursor"]);
    }
}
