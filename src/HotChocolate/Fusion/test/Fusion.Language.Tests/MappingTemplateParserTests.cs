namespace HotChocolate.Fusion.Language;

public sealed class MappingTemplateParserTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("/users", "/users")]
    [InlineData("/users/{$args.id}", "/users/{$args.id}")]
    [InlineData("/a/{$args.x}/b?c={$context.y->first()}", "/a/{$args.x}/b?c={$context.y->first()}")]
    [InlineData("/users/{$args.userId}/orders?first={$context.pageSize}", "/users/{$args.userId}/orders?first={$context.pageSize}")]
    [InlineData("{$args.o.{ a b }}", "{$args.o.{ a, b }}")]
    [InlineData("x{$(\"}\")}y", "x{$(\"}\")}y")]
    [InlineData("{$args.x ?? $args.y | $args.z}", "{$args.x ?? $args.y | $args.z}")]
    public void ParseTemplate_Valid(string source, string expected)
    {
        // act
        var template = MappingTemplateParser.Parse(source);

        // assert
        Assert.Equal(expected, template.ToString());
    }

    [Fact]
    public void ParseTemplate_Should_KeepOrderedPartsAndTextVerbatim()
    {
        // act
        var template = MappingTemplateParser.Parse("a\u0001{$args.x}/{$args.y}z");

        // assert
        Assert.Equal(
            [typeof(TemplateTextNode), typeof(TemplateExpressionNode), typeof(TemplateTextNode),
                typeof(TemplateExpressionNode), typeof(TemplateTextNode)],
            template.Parts.Select(part => part.GetType()));
        Assert.Equal("a\u0001{$args.x}/{$args.y}z", template.ToString());
    }

    [Fact]
    public void ParseTemplate_Should_HaveNoParts_WhenEmpty()
    {
        // act
        var template = MappingTemplateParser.Parse("");

        // assert
        Assert.Empty(template.Parts);
    }

    [Fact]
    public void ParseTemplate_Valid_Should_PreserveLocationsOnSecondLine()
    {
        // act
        var template = MappingTemplateParser.Parse("a\r\nxx{$args.id}tail");

        // assert
        var expression = Assert.IsType<TemplateExpressionNode>(template.Parts[1]);
        Assert.Equal(new Location(5, 15, 2, 3), expression.Location);
        Assert.Equal(2, expression.Value.Location!.Line);
        Assert.Equal(4, expression.Value.Location!.Column);
        Assert.Equal("a\r\nxx{$args.id}tail", template.ToString());
    }

    [Theory]
    [InlineData("/users/{$args.id", 7, 1, 8)]
    [InlineData("{}", 2, 1, 2)]
    [InlineData("a{$args.id}\nxx{$args.}", 22, 2, 10)]
    public void ParseTemplate_Invalid(string source, int position, int line, int column)
    {
        // act
        var error = Assert.Throws<FieldSelectionMapSyntaxException>(() => MappingTemplateParser.Parse(source));

        // assert
        Assert.Equal((position, line, column), (error.Position, error.Line, error.Column));
    }
}
