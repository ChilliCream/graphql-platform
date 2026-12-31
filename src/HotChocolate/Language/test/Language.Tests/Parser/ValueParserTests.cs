namespace HotChocolate.Language;

public sealed class ValueParserTests
{
    [InlineData("true", true, typeof(BooleanValueNode))]
    [InlineData("false", false, typeof(BooleanValueNode))]
    [InlineData("0", "0", typeof(IntValueNode))]
    [InlineData("123", "123", typeof(IntValueNode))]
    [InlineData("-123", "-123", typeof(IntValueNode))]
    [InlineData("2.3e-5", "2.3e-5", typeof(FloatValueNode))]
    [InlineData("2.3e+5", "2.3e+5", typeof(FloatValueNode))]
    [InlineData("123.456", "123.456", typeof(FloatValueNode))]
    [InlineData("\"123\"", "123", typeof(StringValueNode))]
    [InlineData("\"\"\"123\n456\"\"\"", "123\n456", typeof(StringValueNode))]
    [InlineData("\"\\u0031\"", "1", typeof(StringValueNode))]
    [InlineData("\"\\u004E\"", "N", typeof(StringValueNode))]
    [InlineData("\"\\u0061\"", "a", typeof(StringValueNode))]
    [InlineData("\"\\u003A\"", ":", typeof(StringValueNode))]
    [InlineData("FOO", "FOO", typeof(EnumValueNode))]
    [Theory]
    public void ParseSimpleValue(
        string value,
        object expectedValue,
        Type expectedNodeType)
    {
        // arrange
        // act
        var valueNode = ParseValue(value);

        // assert
        Assert.Equal(expectedNodeType, valueNode.GetType());
        Assert.Equal(expectedValue, valueNode.Value);
    }

    [Fact]
    public void ZeroZeroIsNotAllowed()
    {
        // arrange
        // act
        static void Action() => ParseValue("00");

        // assert
        Assert.Throws<SyntaxException>(Action);
    }

    [Fact]
    public void ParseSingleLineBlockString_Should_Preserve_Block_Flag()
    {
        // arrange
        // act
        var valueNode = ParseValue("\"\"\"foo\"\"\"");

        // assert
        var stringValue = Assert.IsType<StringValueNode>(valueNode);
        Assert.Equal("foo", stringValue.Value);
        Assert.True(stringValue.Block);
    }

    [Theory]
    [InlineData("\"\"\"\ns\n\"\"\"", "s")]
    [InlineData("\"\"\"\r\ns\r\n\"\"\"", "s")]
    [InlineData("\"\"\"s\n\"\"\"", "s")]
    public void ParseBlockString_Should_RemoveTrailingLineBreak_When_LastLineHasOneCharacter(
        string blockString,
        string expected)
    {
        // arrange
        // act
        var valueNode = ParseValue(blockString);

        // assert
        Assert.Equal(expected, Assert.IsType<StringValueNode>(valueNode).Value);
    }

    [Theory]
    [InlineData("\"\"\"  \n  a\n  \"\"\"", "a")]
    [InlineData("\"\"\"\n    a\n  \n    b\n\"\"\"", "a\n\nb")]
    [InlineData("\"\"\"\n\n      a\n\n  \"\"\"", "a")]
    public void ParseBlockString_Should_TreatLinesAsBlank_When_TheyContainOnlyWhitespace(
        string blockString,
        string expected)
    {
        // arrange
        // act
        var valueNode = ParseValue(blockString);

        // assert
        Assert.Equal(expected, Assert.IsType<StringValueNode>(valueNode).Value);
    }

    private static IValueNode ParseValue(string value)
        => Utf8GraphQLParser.Syntax.ParseValueLiteral(value, true);

    // https://github.com/graphql/graphql-spec/pull/601#issuecomment-518954455
    // Int
    [InlineData("0xF1")]
    [InlineData("0b10")]
    [InlineData("123abc")]
    [InlineData("1_234")]
    // Float
    [InlineData("1.23f")]
    [InlineData("1.234_5")]
    [InlineData("1.2e3.")]
    [Theory]
    public void NameStartFollowingNumberIsNotAllowed(string input)
    {
        // arrange
        // act
        void Action() => ParseValue(input);

        // assert
        Assert.Throws<SyntaxException>(Action);
    }
}
