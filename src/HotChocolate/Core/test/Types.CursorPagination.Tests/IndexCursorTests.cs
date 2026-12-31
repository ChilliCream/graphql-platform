namespace HotChocolate.Types.Pagination;

public sealed class IndexCursorTests
{
    [Fact]
    public void TryParse_Should_ReturnIndex_When_CursorHas16Characters()
    {
        // arrange
        var cursor = Convert.ToBase64String("2147483647"u8);
        Assert.Equal(16, cursor.Length);

        // act
        var success = IndexCursor.TryParse(cursor, out var index);

        // assert
        Assert.True(success);
        Assert.Equal(int.MaxValue, index);
    }

    [Fact]
    public void TryParse_Should_ReturnFalse_When_CursorIsLongerThan16Characters()
    {
        // arrange
        var cursor = Convert.ToBase64String("0000000000041"u8);
        Assert.Equal(20, cursor.Length);

        // act
        var success = IndexCursor.TryParse(cursor, out var index);

        // assert
        Assert.False(success);
        Assert.Equal(-1, index);
    }

    [Fact]
    public void TryParse_Should_ReturnFalse_When_CursorHas16MultiByteCharacters()
    {
        // arrange
        var cursor = new string('€', 16);

        // act
        var success = IndexCursor.TryParse(cursor, out var index);

        // assert
        Assert.False(success);
        Assert.Equal(-1, index);
    }
}
