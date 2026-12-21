namespace HotChocolate.Fusion.Transport;

public sealed class FileReferenceTests
{
    [Fact]
    public void Constructor_Should_ThrowArgumentException_When_FileNameIsWhitespace()
    {
        // act
        var exception = Assert.Throws<ArgumentException>(
            static () => new FileReference(Stream.Null, fileName: " "));

        // assert
        Assert.Equal(
            "Value cannot be null or whitespace. (Parameter 'fileName')",
            exception.Message);
    }
}
