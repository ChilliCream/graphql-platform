using SyntaxTokenInfo = HotChocolate.Fusion.Language.Utilities.FieldSelectionMapSyntaxTokenInfo;

namespace HotChocolate.Fusion.Language;

public sealed class FieldSelectionMapReaderTests
{
    [Fact]
    public void Read_PathSegmentSingleFieldName_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("field1");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_PathSegmentNestedFieldName_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("field1.field2");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_PathSegmentWithTypeName_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("field1<Type1>.field2");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_ContextPath_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("$userContext.userCurrency.isoCode");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_PathWithTypeName_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("<Type1>.field1");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_SelectedListValue_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("[field1]");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_SelectedObjectValue_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("{ field1: field1 }");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_SelectedObjectValueNoSelectedValue_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("{ field1 }");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_SelectedObjectValueMultipleFieldsNoSelectedValue_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("{ field1, field2 }");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_SelectedValueMultiplePaths_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("field1<Type1>.field2 | field1<Type2>.field2");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_WithoutComma_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("{ field1 field2 }");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_WithWhiteSpace_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader(" field1 . field2 ");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_IntValue_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("123");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_NegativeIntValue_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("-123");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_FloatValue_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("1.5");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_FloatValueWithExponent_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("1.5e3");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_StringValue_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("\"hello\"");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_StringValueWithEscapeSequence_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("\"a\\\"b\"");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_BlockStringValue_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("\"\"\"block\"\"\"");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_Parentheses_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("()");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_FieldWithArgument_MatchesSnapshot()
    {
        // arrange
        var reader = new FieldSelectionMapReader("width(unit: IMPERIAL)");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_TokensAfterMultiLineBlockString_MatchesSnapshot()
    {
        // arrange
        // The block string spans two lines, so tokens after it must be tracked on line 2.
        var reader = new FieldSelectionMapReader("f(a: \"\"\"x\ny\"\"\", b: 1)");
        List<SyntaxTokenInfo> readTokens = [];

        // act
        while (reader.Read())
        {
            readTokens.Add(SyntaxTokenInfo.FromReader(reader));
        }

        // assert
        readTokens.MatchSnapshot();
    }

    [Fact]
    public void Read_UnterminatedString_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act()
        {
            var reader = new FieldSelectionMapReader("\"abc");

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Unterminated string value.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("\"\"\"abc")]
    [InlineData("\"\"\"abc\"\"")]
    public void Read_UnterminatedBlockString_ThrowsSyntaxException(string sourceText)
    {
        // arrange & act
        void Act()
        {
            var reader = new FieldSelectionMapReader(sourceText);

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Unterminated string value.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Read_StringWithRawLineFeed_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act()
        {
            var reader = new FieldSelectionMapReader("f(a: \"x\ny\")");

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Unterminated string value.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Read_StringWithTrailingBackslash_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act()
        {
            var reader = new FieldSelectionMapReader("\"abc\\");

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Unterminated string value.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Read_NumberFollowedByPeriod_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act()
        {
            var reader = new FieldSelectionMapReader("1.");

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Invalid number, expected a digit but got ' '.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Read_FloatWithoutFractionDigits_ThrowsSyntaxException()
    {
        // arrange & act
        // The period is followed by a name character, so the fractional part has no digit.
        static void Act()
        {
            var reader = new FieldSelectionMapReader("1.a");

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Invalid number, expected a digit but got 'a'.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Read_LeadingZero_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act()
        {
            var reader = new FieldSelectionMapReader("01");

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Invalid number, unexpected digit after 0: '1'.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Read_NameCharacterFollowingNumber_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act()
        {
            var reader = new FieldSelectionMapReader("1foo");

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Unexpected character 'f' following a number.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Read_PeriodFollowingNumber_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act()
        {
            var reader = new FieldSelectionMapReader("1.5.x");

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Unexpected character '.' following a number.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("1e")]
    [InlineData("1e+")]
    public void Read_IncompleteExponent_ThrowsSyntaxException(string sourceText)
    {
        // arrange & act
        void Act()
        {
            var reader = new FieldSelectionMapReader(sourceText);

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Invalid number, expected a digit but got ' '.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Read_LoneMinus_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act()
        {
            var reader = new FieldSelectionMapReader("f(a: -)");

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Invalid number, expected a digit but got ')'.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Read_WithTokenLimitExceeded_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act()
        {
            var reader = new FieldSelectionMapReader("field1.field2", maxAllowedTokens: 2);

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Source text contains more than 2 tokens. Parsing aborted.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Read_UnexpectedCharacter_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act()
        {
            var reader = new FieldSelectionMapReader("field1*field2");

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Unexpected character '*'.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData(",")]
    [InlineData(", \n\t")]
    public void GetNextTokenKind_Should_ReturnEndOfFile_When_OnlyInsignificantCharactersRemain(
        string sourceText)
    {
        // arrange
        var reader = new FieldSelectionMapReader(sourceText);

        // act
        var tokenKind = reader.GetNextTokenKind();

        // assert
        Assert.Equal(FieldSelectionMapTokenKind.EndOfFile, tokenKind);
    }

    [Fact]
    public void GetNextTokenKind_Should_SkipLeadingInsignificantCharacters_When_TokenFollows()
    {
        // arrange
        var reader = new FieldSelectionMapReader(" , field");

        // act
        var tokenKind = reader.GetNextTokenKind();

        // assert
        Assert.Equal(FieldSelectionMapTokenKind.Name, tokenKind);
    }

    [Fact]
    public void Read_FunctionCall_ProducesArrowToken()
    {
        // arrange
        var reader = new FieldSelectionMapReader("a ->f(-1)");
        List<FieldSelectionMapTokenKind> kinds = [];

        // act
        while (reader.Read())
        {
            kinds.Add(reader.TokenKind);
        }

        // assert
        Assert.Equal(
            [
                FieldSelectionMapTokenKind.Name,
                FieldSelectionMapTokenKind.Arrow,
                FieldSelectionMapTokenKind.Name,
                FieldSelectionMapTokenKind.LeftParenthesis,
                FieldSelectionMapTokenKind.IntValue,
                FieldSelectionMapTokenKind.RightParenthesis
            ],
            kinds);
    }

    [Fact]
    public void Read_Should_ProduceCommaTokens_When_CommasAreNotSkipped()
    {
        // arrange
        var reader = new FieldSelectionMapReader("a, b c,, d");
        List<FieldSelectionMapTokenKind> kinds = [];

        // act
        while (reader.Read(skipCommas: false))
        {
            kinds.Add(reader.TokenKind);
        }

        // assert
        Assert.Equal(
            [
                FieldSelectionMapTokenKind.Name,
                FieldSelectionMapTokenKind.Comma,
                FieldSelectionMapTokenKind.Name,
                FieldSelectionMapTokenKind.Name,
                FieldSelectionMapTokenKind.Comma,
                FieldSelectionMapTokenKind.Comma,
                FieldSelectionMapTokenKind.Name
            ],
            kinds);
    }

    [Fact]
    public void Read_Should_NotCountCommasTowardTokenLimit_When_LimitIsSet()
    {
        // arrange
        var reader = new FieldSelectionMapReader("a,,, b", maxAllowedTokens: 2);
        List<FieldSelectionMapTokenKind> kinds = [];

        // act
        while (reader.Read(skipCommas: false))
        {
            kinds.Add(reader.TokenKind);
        }

        // assert
        Assert.Equal(
            [
                FieldSelectionMapTokenKind.Name,
                FieldSelectionMapTokenKind.Comma,
                FieldSelectionMapTokenKind.Comma,
                FieldSelectionMapTokenKind.Comma,
                FieldSelectionMapTokenKind.Name
            ],
            kinds);
    }

    [Fact]
    public void Read_Should_ProduceFatArrowToken_When_SourceContainsLambda()
    {
        // arrange
        var reader = new FieldSelectionMapReader("x =>x.a");
        List<FieldSelectionMapTokenKind> kinds = [];

        // act
        while (reader.Read())
        {
            kinds.Add(reader.TokenKind);
        }

        // assert
        Assert.Equal(
            [
                FieldSelectionMapTokenKind.Name,
                FieldSelectionMapTokenKind.FatArrow,
                FieldSelectionMapTokenKind.Name,
                FieldSelectionMapTokenKind.Period,
                FieldSelectionMapTokenKind.Name
            ],
            kinds);
    }

    [Fact]
    public void GetNextTokenKind_Should_ReturnFatArrow_When_FatArrowFollowsName()
    {
        // arrange
        var reader = new FieldSelectionMapReader("x  => x");
        reader.Read(); // x

        // act
        var tokenKind = reader.GetNextTokenKind();

        // assert
        Assert.Equal(FieldSelectionMapTokenKind.FatArrow, tokenKind);
    }

    [Theory]
    [InlineData("x  => x", false, nameof(FieldSelectionMapTokenKind.FatArrow))]
    [InlineData("x , => x", false, nameof(FieldSelectionMapTokenKind.Comma))]
    [InlineData("x , => x", true, nameof(FieldSelectionMapTokenKind.FatArrow))]
    [InlineData("x ,, \n=> x", true, nameof(FieldSelectionMapTokenKind.FatArrow))]
    public void GetNextTokenKind_Should_ReportComma_When_CommaPrecedesNextToken(
        string sourceText,
        bool skipCommas,
        string expectedTokenKind)
    {
        // arrange
        var reader = new FieldSelectionMapReader(sourceText);
        reader.Read(); // x

        // act
        var tokenKind = reader.GetNextTokenKind(skipCommas);

        // assert
        Assert.Equal(expectedTokenKind, tokenKind.ToString());
    }

    [Theory]
    [InlineData("x = y")]
    [InlineData("x =")]
    public void Read_Should_ThrowSyntaxException_When_EqualsSignHasNoGreaterThan(string sourceText)
    {
        // arrange & act
        void Act()
        {
            var reader = new FieldSelectionMapReader(sourceText);

            while (reader.Read())
            {
            }
        }

        // assert
        Assert.Equal(
            "Unexpected character '='.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Read_Should_ProduceQuestionQuestionToken_When_SourceContainsCoalesce()
    {
        // arrange
        var reader = new FieldSelectionMapReader("a ??b??$(1)");
        List<FieldSelectionMapTokenKind> kinds = [];

        // act
        while (reader.Read())
        {
            kinds.Add(reader.TokenKind);
        }

        // assert
        Assert.Equal(
            [
                FieldSelectionMapTokenKind.Name,
                FieldSelectionMapTokenKind.QuestionQuestion,
                FieldSelectionMapTokenKind.Name,
                FieldSelectionMapTokenKind.QuestionQuestion,
                FieldSelectionMapTokenKind.Dollar,
                FieldSelectionMapTokenKind.LeftParenthesis,
                FieldSelectionMapTokenKind.IntValue,
                FieldSelectionMapTokenKind.RightParenthesis
            ],
            kinds);
    }

    [Theory]
    [InlineData("a ?? b", true, nameof(FieldSelectionMapTokenKind.QuestionQuestion))]
    [InlineData("a ?? b", false, nameof(FieldSelectionMapTokenKind.QuestionQuestion))]
    [InlineData("a , ?? b", true, nameof(FieldSelectionMapTokenKind.QuestionQuestion))]
    [InlineData("a , ?? b", false, nameof(FieldSelectionMapTokenKind.Comma))]
    public void GetNextTokenKind_Should_ReturnQuestionQuestion_When_CoalesceFollowsName(
        string sourceText,
        bool skipCommas,
        string expectedTokenKind)
    {
        // arrange
        var reader = new FieldSelectionMapReader(sourceText);
        reader.Read(); // a

        // act
        var tokenKind = reader.GetNextTokenKind(skipCommas);

        // assert
        Assert.Equal(expectedTokenKind, tokenKind.ToString());
    }

    [Theory]
    [InlineData("a ? b")]
    [InlineData("a ?")]
    [InlineData("a ?!")]
    public void Read_Should_ThrowSyntaxException_When_QuestionMarkIsNotDoubled(string sourceText)
    {
        // arrange & act
        void Act()
        {
            var reader = new FieldSelectionMapReader(sourceText);

            while (reader.Read())
            {
            }
        }

        // assert
        Assert.Equal(
            "Unexpected character '?'.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("'hello'", "hello")]
    [InlineData("''", "")]
    [InlineData("'say \"hi\"'", "say \"hi\"")]
    [InlineData("'it\\'s'", "it\\'s")]
    [InlineData("'a\\\\'", "a\\\\")]
    [InlineData("'a,b'", "a,b")]
    public void Read_Should_ProduceStringValueToken_When_StringIsSingleQuoted(
        string sourceText,
        string expectedValue)
    {
        // arrange
        var reader = new FieldSelectionMapReader(sourceText);

        // act
        reader.Read();

        // assert
        Assert.Equal(FieldSelectionMapTokenKind.StringValue, reader.TokenKind);
        Assert.Equal(expectedValue, reader.Value.ToString());
        Assert.Equal(0, reader.Start);
        Assert.Equal(sourceText.Length, reader.End);
    }

    [Fact]
    public void Read_Should_ProduceStringValueTokens_When_QuoteStylesAreMixed()
    {
        // arrange
        var reader = new FieldSelectionMapReader("a.'b-c'.\"d-e\"");
        List<FieldSelectionMapTokenKind> kinds = [];

        // act
        while (reader.Read())
        {
            kinds.Add(reader.TokenKind);
        }

        // assert
        Assert.Equal(
            [
                FieldSelectionMapTokenKind.Name,
                FieldSelectionMapTokenKind.Period,
                FieldSelectionMapTokenKind.StringValue,
                FieldSelectionMapTokenKind.Period,
                FieldSelectionMapTokenKind.StringValue
            ],
            kinds);
    }

    [Theory]
    [InlineData("'abc")]
    [InlineData("'abc\\'")]
    [InlineData("'abc\\")]
    [InlineData("'abc\"")]
    [InlineData("'abc\ndef'")]
    public void Read_Should_ThrowSyntaxException_When_SingleQuotedStringIsUnterminated(string sourceText)
    {
        // arrange & act
        void Act()
        {
            var reader = new FieldSelectionMapReader(sourceText);

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            "Unterminated string value.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("'\\q'", "Invalid character escape sequence: `\\q`.")]
    [InlineData("\"\\'\"", "Invalid character escape sequence: `\\'`.")]
    [InlineData("'a\u0001'", "Invalid character within string: `\u0001`.")]
    public void Read_Should_ThrowSyntaxException_When_StringEscapeOrCharacterIsInvalid(
        string sourceText,
        string expectedMessage)
    {
        // arrange & act
        void Act()
        {
            var reader = new FieldSelectionMapReader(sourceText);

            while (reader.Read())
            { }
        }

        // assert
        Assert.Equal(
            expectedMessage,
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("a 'b'", true)]
    [InlineData("a , 'b'", true)]
    [InlineData("a , 'b'", false)]
    public void GetNextTokenKind_Should_ReturnStringValue_When_SingleQuotedStringFollows(
        string sourceText,
        bool skipCommas)
    {
        // arrange
        var reader = new FieldSelectionMapReader(sourceText);
        reader.Read(); // a

        // act
        var tokenKind = reader.GetNextTokenKind(skipCommas);

        // assert
        Assert.Equal(
            skipCommas || !sourceText.Contains(',')
                ? FieldSelectionMapTokenKind.StringValue
                : FieldSelectionMapTokenKind.Comma,
            tokenKind);
    }
}
