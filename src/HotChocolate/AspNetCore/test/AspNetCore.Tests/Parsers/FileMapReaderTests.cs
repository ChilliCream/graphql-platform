namespace HotChocolate.AspNetCore.Parsers;

public class FileMapReaderTests
{
    [Fact]
    public void Read_Should_ReturnPathsByFileKey_When_MapHasMaxFileKeysAndMaxPaths()
    {
        // arrange
        const string json = """{ "0": ["variables.a", "variables.b"], "1": ["variables.c"] }""";

        // act
        var map = FileMapReader.Read(json, maxFileKeys: 2, maxPaths: 3);

        // assert
        Assert.Collection(
            map!,
            entry =>
            {
                Assert.Equal("0", entry.Key);
                Assert.Equal(["variables.a", "variables.b"], entry.Value);
            },
            entry =>
            {
                Assert.Equal("1", entry.Key);
                Assert.Equal(["variables.c"], entry.Value);
            });
    }

    [Fact]
    public void Read_Should_Throw_When_MapHasMoreThanMaxFileKeys()
    {
        // arrange
        const string json = """{ "0": null, "1": null, "2": null }""";
        static void Read() => FileMapReader.Read(json, maxFileKeys: 2, maxPaths: 1024);

        // act
        var exception = Assert.Throws<GraphQLRequestException>(Read);

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal("The multipart form could not be read.", error.Message);
        Assert.Equal("HC0033", error.Code);
        Assert.Equal("Form value count limit 2 exceeded.", error.Extensions?["underlyingError"]);
    }

    [Fact]
    public void Read_Should_Throw_When_MapHasMoreThanMaxPaths()
    {
        // arrange
        const string json = """{ "0": ["variables.a", "variables.b"], "1": ["variables.c"] }""";
        static void Read() => FileMapReader.Read(json, maxFileKeys: 1024, maxPaths: 2);

        // act
        var exception = Assert.Throws<GraphQLRequestException>(Read);

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal("The multipart form could not be read.", error.Message);
        Assert.Equal("HC0033", error.Code);
        Assert.Equal("Form value count limit 2 exceeded.", error.Extensions?["underlyingError"]);
    }

    [Fact]
    public void Read_Should_KeepLastPaths_When_FileKeyRepeats()
    {
        // arrange
        const string json = """{ "0": ["variables.a"], "0": ["variables.b"] }""";

        // act
        var map = FileMapReader.Read(json, maxFileKeys: 1024, maxPaths: 1024);

        // assert
        var entry = Assert.Single(map!);
        Assert.Equal("0", entry.Key);
        Assert.Equal(["variables.b"], entry.Value);
    }

    [Fact]
    public void Read_Should_ReturnNull_When_MapIsNull()
    {
        // arrange
        const string json = "null";

        // act
        var map = FileMapReader.Read(json, maxFileKeys: 1024, maxPaths: 1024);

        // assert
        Assert.Null(map);
    }

    [Fact]
    public void Read_Should_ReturnNullPath_When_PathIsNull()
    {
        // arrange
        const string json = """{ "0": ["variables.a", null] }""";

        // act
        var map = FileMapReader.Read(json, maxFileKeys: 1024, maxPaths: 1024);

        // assert
        var entry = Assert.Single(map!);
        Assert.Equal("0", entry.Key);
        Assert.Collection(
            entry.Value,
            path => Assert.Equal("variables.a", path),
            Assert.Null);
    }

    [Fact]
    public void Read_Should_ReturnNullPaths_When_FileKeyMapsToNull()
    {
        // arrange
        const string json = """{ "0": null }""";

        // act
        var map = FileMapReader.Read(json, maxFileKeys: 1024, maxPaths: 1024);

        // assert
        var entry = Assert.Single(map!);
        Assert.Equal("0", entry.Key);
        Assert.Null(entry.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("data")]
    [InlineData("[]")]
    [InlineData(""" "variables.a" """)]
    [InlineData("""{ "0": "variables.a" }""")]
    [InlineData("""{ "0": [1] }""")]
    [InlineData("""{ "0": [["variables.a"]] }""")]
    [InlineData("""{ "0": ["\uD800"] }""")]
    [InlineData("""{ "\uD800": ["variables.a"] }""")]
    [InlineData("""{ "0": ["variables.a"], }""")]
    [InlineData("""{ "0": ["variables.a"] } {}""")]
    [InlineData("""{ "0": ["variables.a"]""")]
    public void Read_Should_Throw_When_MapIsNotAnObjectOfPathArrays(string json)
    {
        // arrange
        void Read() => FileMapReader.Read(json, maxFileKeys: 1024, maxPaths: 1024);

        // act
        var exception = Assert.Throws<GraphQLRequestException>(Read);

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(
            "Invalid JSON in the `map` multipart field; Expected type of Dictionary<string, string[]>.",
            error.Message);
        Assert.Equal("HC0043", error.Code);
    }
}
