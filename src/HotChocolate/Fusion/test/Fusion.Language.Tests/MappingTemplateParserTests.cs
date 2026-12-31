namespace HotChocolate.Fusion.Language;

public sealed class MappingTemplateParserTests
{
    [Fact]
    public void ParseTemplate_Valid()
    {
        // arrange
        string[] sources =
        [
            "",
            "/users",
            "/users/{$args.id}",
            "/a/{$args.x}/b?c={$context.y->first()}",
            "/users/{$args.userId}/orders?first={$context.pageSize}",
            "{$args.o.{ a b }}",
            "x{$(\"}\")}y",
            "{$args.x ?? $args.y | $args.z}"
        ];

        // act
        var printed = sources.Select(source => MappingTemplateParser.Parse(source).ToString()).ToArray();

        // assert
        printed.MatchInlineSnapshots(
        [
            "",
            "/users",
            "/users/{$args.id}",
            "/a/{$args.x}/b?c={$context.y->first()}",
            "/users/{$args.userId}/orders?first={$context.pageSize}",
            "{$args.o.{ a, b }}",
            "x{$(\"}\")}y",
            "{$args.x ?? $args.y | $args.z}"
        ]);
    }

    [Theory]
    [InlineData("{[id]}")]
    [InlineData("{$args.x | [id]}")]
    [InlineData("{$args.x ?? [id]}")]
    public void ParseTemplate_Should_RejectRootList_When_ExpressionContainsOne(string source)
    {
        // act and assert
        Assert.Throws<FieldSelectionMapSyntaxException>(() => MappingTemplateParser.Parse(source));
    }

    [Fact]
    public void ParseTemplate_Should_KeepOrderedPartsAndTextVerbatim_When_TemplateContainsExpressions()
    {
        // act
        var template = MappingTemplateParser.Parse("a\u0001{$args.x}/{$args.y}z");

        // assert
        Assert.Equal(
            [typeof(TemplateTextNode), typeof(TemplateExpressionNode), typeof(TemplateTextNode),
                typeof(TemplateExpressionNode), typeof(TemplateTextNode)],
            template.Parts.Select(part => part.GetType()));
        template.ToString().MatchInlineSnapshot("a\u0001{$args.x}/{$args.y}z");
    }

    [Fact]
    public void ParseTemplate_Should_HaveNoParts_When_Empty()
    {
        // act
        var template = MappingTemplateParser.Parse("");

        // assert
        Assert.Empty(template.Parts);
    }

    [Fact]
    public void ParseTemplate_Should_PreserveLocations_When_ExpressionIsOnSecondLine()
    {
        // act
        var template = MappingTemplateParser.Parse("a\r\nxx{$args.id}tail");

        // assert
        var expression = Assert.IsType<TemplateExpressionNode>(template.Parts[1]);
        Assert.Equal(new Location(5, 15, 2, 3), expression.Location);
        Assert.Equal(2, expression.Value.Location!.Line);
        Assert.Equal(4, expression.Value.Location!.Column);
        template.ToString().MatchInlineSnapshot("a\r\nxx{$args.id}tail");
    }

    [Fact]
    public void ParseTemplate_Should_PreserveStringError_When_StringContainsNewline()
    {
        // act
        var error = Assert.Throws<FieldSelectionMapSyntaxException>(
            () => MappingTemplateParser.Parse("prefix{$(\"abc\n"));

        // assert
        Assert.Equal("Unterminated string value.", error.Message);
        Assert.Equal((13, 1, 10), (error.Position, error.Line, error.Column));
    }

    [Theory]
    [InlineData("$(\"abc")]
    [InlineData("$(\"abc\\")]
    [InlineData("$(\"\"\"abc")]
    public void Parse_Should_PreserveStringError_When_StringEndsAtEndOfInput(string source)
    {
        // act
        var error = Assert.Throws<FieldSelectionMapSyntaxException>(() => FieldSelectionMapParser.Parse(source));

        // assert
        Assert.Equal("Unterminated string value.", error.Message);
    }

    [Theory]
    [InlineData("/users/{$args.id", 7, 1, 8)]
    [InlineData("{}", 2, 1, 2)]
    [InlineData("a{$args.id}\nxx{$args.}", 22, 2, 10)]
    [InlineData("prefix{$(\"abc", 6, 1, 7)]
    [InlineData("prefix{$(\"abc\\", 6, 1, 7)]
    [InlineData("prefix{$(\"\"\"abc", 6, 1, 7)]
    [InlineData("prefix{$(1e+", 6, 1, 7)]
    [InlineData("a\nxx{$(\"abc", 4, 2, 3)]
    public void ParseTemplate_Invalid(string source, int position, int line, int column)
    {
        // act
        var error = Assert.Throws<FieldSelectionMapSyntaxException>(() => MappingTemplateParser.Parse(source));

        // assert
        Assert.Equal((position, line, column), (error.Position, error.Line, error.Column));
    }

    [Theory]
    [InlineData("a{$('{')}b", "a{$(\"{\")}b")]
    [InlineData("{$('}')}", "{$(\"}\")}")]
    [InlineData("/x/{$('{}')}/y", "/x/{$(\"{}\")}/y")]
    [InlineData("{$args.'a}b'}", "{$args.'a}b'}")]
    [InlineData("{$args.'a{b'->first()}", "{$args.'a{b'->first()}")]
    public void ParseTemplate_Should_KeepExpressionOpen_When_QuotedStringContainsBrace(
        string source,
        string expected)
    {
        // act
        var template = MappingTemplateParser.Parse(source);

        // assert
        Assert.Equal(expected, template.ToString());
    }
}
