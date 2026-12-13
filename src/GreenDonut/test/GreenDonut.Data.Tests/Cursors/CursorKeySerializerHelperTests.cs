using System.Text;
using GreenDonut.Data.Cursors.Serializers;

namespace GreenDonut.Data.Cursors;

public static class CursorKeySerializerHelperTests
{
    private static readonly ICursorKeySerializer s_serializer = new StringCursorKeySerializer();

    [Fact]
    public static void Parse_Null_ReturnsNull()
    {
        // arrange
        var formattedKey = CursorKeySerializerHelper.Null;

        // act
        var result = CursorKeySerializerHelper.Parse(formattedKey, s_serializer);

        // assert
        Assert.Null(result);
    }

    [Fact]
    public static void Parse_EscapedNull_ReturnsEscapedNull()
    {
        // arrange
        var formattedKey = CursorKeySerializerHelper.EscapedNull;

        // act
        var result = CursorKeySerializerHelper.Parse(formattedKey, s_serializer);

        // assert
        Assert.Equal("\\null", result);
    }

    [Fact]
    public static void Parse_NoColons_ReturnsParsedValue()
    {
        // arrange
        var formattedKey = "testvalue"u8.ToArray();
        const string expectedValue = "testvalue";

        // act
        var result = CursorKeySerializerHelper.Parse(formattedKey, s_serializer);

        // assert
        Assert.Equal(expectedValue, result);
    }

    [Fact]
    public static void Parse_WithEscapedColons_ReturnsParsedValue()
    {
        // arrange
        var formattedKey = "part1\\:part2"u8.ToArray();
        const string expectedValue = "part1:part2";

        // act
        var result = CursorKeySerializerHelper.Parse(formattedKey, s_serializer);

        // assert
        Assert.Equal(expectedValue, result);
    }

    [Fact]
    public static void TryFormat_NullKey_FormatsToNull()
    {
        // arrange
        object? key = null;
        var buffer = new byte[CursorKeySerializerHelper.Null.Length];

        // act
        var success = CursorKeySerializerHelper.TryFormat(key, s_serializer, buffer, out var written);

        // assert
        Assert.True(success);
        Assert.Equal(CursorKeySerializerHelper.Null.Length, written);
        Assert.True(CursorKeySerializerHelper.Null.SequenceEqual(buffer));
    }

    [Fact]
    public static void TryFormat_EscapedNull_FormatsToEscapedNull()
    {
        // arrange
        object key = "\\null";
        var buffer = new byte[CursorKeySerializerHelper.EscapedNull.Length];

        // act
        var success = CursorKeySerializerHelper.TryFormat(key, s_serializer, buffer, out var written);

        // assert
        Assert.True(success);
        Assert.Equal(CursorKeySerializerHelper.EscapedNull.Length, written);
        Assert.True(CursorKeySerializerHelper.EscapedNull.SequenceEqual(buffer));
    }

    [Fact]
    public static void TryFormat_StringWithoutColons_FormatsCorrectly()
    {
        // arrange
        object key = "testvalue";
        Span<byte> buffer = new byte[10];

        // act
        var success = CursorKeySerializerHelper.TryFormat(key, s_serializer, buffer, out var written);

        // assert
        Assert.True(success);
        Assert.Equal(9, written); // "testvalue" is 9 bytes
        Assert.Equal("testvalue", Encoding.UTF8.GetString(buffer[..written]));
    }

    [Fact]
    public static void TryFormat_Should_IgnoreColon_When_ColonIsBehindWrittenBytes()
    {
        // arrange
        object key = "testvalue";
        Span<byte> buffer = "xxxxxxxxxxxxxxx:"u8.ToArray();

        // act
        var success = CursorKeySerializerHelper.TryFormat(
            key,
            s_serializer,
            buffer,
            out var written);

        // assert
        Assert.True(success);
        Assert.Equal(9, written);
    }

    [Fact]
    public static void TryFormat_StringWithColons_EscapesAndFormatsCorrectly()
    {
        // arrange
        object key = "part1:part2";
        Span<byte> buffer = new byte[12]; // "part1\\:part2" is 12 bytes

        // act
        var success = CursorKeySerializerHelper.TryFormat(key, s_serializer, buffer, out var written);

        // assert
        Assert.True(success);
        Assert.Equal(12, written); // "part1\\:part2" is 12 bytes
        Assert.Equal("part1\\:part2", Encoding.UTF8.GetString(buffer[..written]));
    }

    [Fact]
    public static void TryFormat_BufferTooSmall_ReturnsFalse()
    {
        // arrange
        object key = "part1:part2";
        var buffer = new byte[10]; // Too small for "part1\\:part2"

        // act
        var success = CursorKeySerializerHelper.TryFormat(key, s_serializer, buffer, out var written);

        // assert
        Assert.False(success);
        Assert.Equal(0, written);
    }

    [Fact]
    public static void TryFormat_Should_ReturnFalse_When_EscapedKeyExceedsBuffer()
    {
        // arrange
        // the key is 9 bytes, its escaped form is 11
        object key = "::abcdefg";
        var buffer = new byte[10];

        // act
        var success = CursorKeySerializerHelper.TryFormat(key, s_serializer, buffer, out var written);

        // assert
        Assert.False(success);
        Assert.Equal(0, written);
    }

    [Fact]
    public static void TryFormat_Should_EscapeColons_When_EscapedKeyFillsBuffer()
    {
        // arrange
        object key = "::abcdefg";
        Span<byte> buffer = new byte[11];

        // act
        var success = CursorKeySerializerHelper.TryFormat(key, s_serializer, buffer, out var written);

        // assert
        Assert.True(success);
        Assert.Equal(@"\:\:abcdefg", Encoding.UTF8.GetString(buffer[..written]));
    }

    [Theory]
    [InlineData(@"a\\b", @"a\b")]
    [InlineData(@"a\:b", "a:b")]
    [InlineData(@"\\\:", @"\:")]
    [InlineData(@"\\\\null", @"\\null")]
    [InlineData(@"a\\", @"a\")]
    public static void Parse_Should_RestoreBackslashesAndColons_When_KeyIsEscaped(string formattedKey, string expected)
    {
        // arrange
        var bytes = Encoding.UTF8.GetBytes(formattedKey);

        // act
        var result = CursorKeySerializerHelper.Parse(bytes, s_serializer);

        // assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(@"a\b")]
    [InlineData(@"a\")]
    [InlineData(@"\n")]
    public static void Parse_Should_Throw_When_EscapeSequenceIsInvalid(string formattedKey)
    {
        // arrange
        var bytes = Encoding.UTF8.GetBytes(formattedKey);

        // act
        var exception = Assert.Throws<FormatException>(() => CursorKeySerializerHelper.Parse(bytes, s_serializer));

        // assert
        Assert.Equal("The cursor value contains an invalid escape sequence.", exception.Message);
    }

    [Theory]
    [InlineData(@"a\b", @"a\\b")]
    [InlineData(@"\", @"\\")]
    [InlineData(@"\null", @"\\null")]
    [InlineData(@"\:\", @"\\\:\\")]
    public static void TryFormat_Should_EscapeBackslashes_When_KeyContainsBackslashes(string key, string expected)
    {
        // arrange
        Span<byte> buffer = new byte[expected.Length];

        // act
        var success = CursorKeySerializerHelper.TryFormat(key, s_serializer, buffer, out var written);

        // assert
        Assert.True(success);
        Assert.Equal(expected, Encoding.UTF8.GetString(buffer[..written]));
    }

    [Fact]
    public static void TryFormat_Should_ReturnFalse_When_EscapedBackslashesExceedBuffer()
    {
        // arrange
        // the key is 5 bytes, its escaped form is 8
        object key = @"a\\b\";
        var buffer = new byte[7];

        // act
        var success = CursorKeySerializerHelper.TryFormat(key, s_serializer, buffer, out var written);

        // assert
        Assert.False(success);
        Assert.Equal(0, written);
    }

    [Theory]
    [InlineData(@"a\\b", true)]
    [InlineData(@"a\:b", false)]
    [InlineData(@"\null", false)]
    [InlineData(@"a\\:b", true)]
    [InlineData("ab", false)]
    public static void ContainsBackslash_Should_FindEscapedBackslash_When_KeyIsFormatted(
        string formattedKey,
        bool expected)
    {
        // arrange
        var bytes = Encoding.UTF8.GetBytes(formattedKey);

        // act
        var result = CursorKeySerializerHelper.ContainsBackslash(bytes);

        // assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public static void String_With_Colon_Format_And_Parse()
    {
        // arrange
        object key = "part1:part2";
        Span<byte> buffer = new byte[1024];

        // act
        CursorKeySerializerHelper.TryFormat(key, s_serializer, buffer, out var written);
        var parsedString = CursorKeySerializerHelper.Parse(buffer[..written], s_serializer);

        // assert
        Assert.Equal(key, parsedString);
    }
}
