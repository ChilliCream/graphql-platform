using HotChocolate.Fusion.ApolloConnect.Mapping;
using HotChocolate.Fusion.Logging;
using HotChocolate.Types.Mutable.Serialization;

namespace HotChocolate.Fusion.ApolloConnect;

public sealed class ApolloTemplateParserTests
{
    [Theory]
    [InlineData("V02")]
    [InlineData("V03")]
    [InlineData("V04")]
    public void Parse_Should_ReadExpression_When_UrlHasInterpolation(string versionText)
    {
        // arrange
        var version = Enum.Parse<ConnectVersion>(versionText);

        // act
        var parts = ApolloTemplateParser.Parse("/users/{$args.id}", version);

        // assert
        Assert.Collection(parts,
            part => Assert.Equal(new ApolloTemplateLiteral(0, 7, "/users/"), part),
            part =>
            {
                var expression = Assert.IsType<ApolloTemplateExpression>(part);
                Assert.Equal((7, 17, "$args.id", version),
                    (expression.Start, expression.End, expression.Text, expression.Mapping.Version));
                Assert.IsType<ApolloPathNode>(expression.Mapping.Value);
            });
    }

    [Fact]
    public void Parse_Should_PreserveLiteralsAndAdjacentExpressions()
    {
        // arrange
        const string text = "  a{$args.id}{$args.name} } ";

        // act
        var parts = ApolloTemplateParser.Parse(text, ConnectVersion.V04);

        // assert
        Assert.Equal(
            [
                (typeof(ApolloTemplateLiteral), 0, 3, "  a"),
                (typeof(ApolloTemplateExpression), 3, 13, "$args.id"),
                (typeof(ApolloTemplateExpression), 13, 25, "$args.name"),
                (typeof(ApolloTemplateLiteral), 25, 28, " } ")
            ],
            parts.Select(part => (part.GetType(), part.Start, part.End, part switch
            {
                ApolloTemplateLiteral literal => literal.Text,
                ApolloTemplateExpression expression => expression.Text,
                _ => null
            })));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  literal } text\n")]
    public void Parse_Should_PreserveLiteralOnly(string text)
    {
        // act
        var parts = ApolloTemplateParser.Parse(text, ConnectVersion.V02);

        // assert
        Assert.Equal(text.Length == 0 ? [] : [new ApolloTemplateLiteral(0, text.Length, text)], parts);
    }

    [Theory]
    [InlineData("{$args.\"}\"}")]
    [InlineData("{$args.'}'}")]
    [InlineData("{$args.\"a\\\"}b\"}")]
    public void Parse_Should_IgnoreBracesInsideQuotedStrings(string text)
    {
        // act
        var parts = ApolloTemplateParser.Parse(text, ConnectVersion.V04);

        // assert
        var part = Assert.IsType<ApolloTemplateExpression>(Assert.Single(parts));
        Assert.Equal((0, text.Length, text[1..^1]), (part.Start, part.End, part.Text));
        Assert.IsType<ApolloPathNode>(part.Mapping.Value);
    }

    [Fact]
    public void Parse_Should_MatchNestedBraces()
    {
        // arrange
        const string text = "pre{$args.items { id }}post";

        // act
        var parts = ApolloTemplateParser.Parse(text, ConnectVersion.V04);

        // assert
        var part = Assert.IsType<ApolloTemplateExpression>(parts[1]);
        Assert.Equal("$args.items { id }", part.Text);
        Assert.Equal(new ApolloTemplateLiteral(text.Length - 4, text.Length, "post"), parts[2]);
        Assert.IsType<ApolloPathNode>(part.Mapping.Value);
    }

    [Theory]
    [InlineData("V02", "# comment")]
    [InlineData("V03", "# comment")]
    [InlineData("V04", "# comment")]
    [InlineData("V02", "# \"unterminated quote")]
    [InlineData("V03", "# \"unterminated quote")]
    [InlineData("V04", "# \"unterminated quote")]
    public void Parse_Should_CloseExpression_When_ClosingBraceFollowsComment(
        string versionText,
        string comment)
    {
        // arrange
        var expressionText = $"$args.id {comment}";
        var text = $"pre{{{expressionText}}}post";

        // act
        var parts = ApolloTemplateParser.Parse(text, Enum.Parse<ConnectVersion>(versionText));

        // assert
        Assert.Equal(3, parts.Length);
        Assert.Equal(
            (new ApolloTemplateLiteral(0, 3, "pre"), new ApolloTemplateLiteral(text.Length - 4, text.Length, "post")),
            (parts[0], parts[2]));
        var expression = Assert.IsType<ApolloTemplateExpression>(parts[1]);
        Assert.Equal((3, text.Length - 4, expressionText),
            (expression.Start, expression.End, expression.Text));
        Assert.IsType<ApolloPathNode>(expression.Mapping.Value);
    }

    [Fact]
    public void Parse_Should_RecognizeQuotedStrings_AfterCommentEnds()
    {
        // arrange
        const string text = "{$args # \"\n .\"}\"}";

        // act
        var parts = ApolloTemplateParser.Parse(text, ConnectVersion.V04);

        // assert
        var expression = Assert.IsType<ApolloTemplateExpression>(Assert.Single(parts));
        Assert.Equal(text[1..^1], expression.Text);
        Assert.IsType<ApolloPathNode>(expression.Mapping.Value);
    }

    [Theory]
    [InlineData("V02")]
    [InlineData("V03")]
    [InlineData("V04")]
    public void Parse_Should_RejectUnterminatedExpression_When_CommentContainsOpeningBrace(
        string versionText)
    {
        // act
        var error = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloTemplateParser.Parse("x{$args.id # {\n}", Enum.Parse<ConnectVersion>(versionText)));

        // assert
        Assert.Equal((1, 1, 2, "Expected '}'."),
            (error.Position, error.Line, error.Column, error.Message));
    }

    [Fact]
    public void Parse_Should_RejectUnterminatedExpression()
    {
        // act
        var error = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloTemplateParser.Parse("first\n /{$args.id", ConnectVersion.V04));

        // assert
        Assert.Equal((8, 2, 3, "Expected '}'."),
            (error.Position, error.Line, error.Column, error.Message));
    }

    [Fact]
    public void Parse_Should_ReportMappingErrorAtTemplateOffset()
    {
        // act
        var error = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloTemplateParser.Parse("prefix\n{$args.}", ConnectVersion.V04));

        // assert
        Assert.Equal((14, 2, 8, "Expected a key after '.'."),
            (error.Position, error.Line, error.Column, error.Message));
    }

    [Fact]
    public void Parse_Should_RejectEmptyExpression()
    {
        // act
        var error = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloTemplateParser.Parse("a{}", ConnectVersion.V04));

        // assert
        Assert.Equal((2, "Expected an expression."), (error.Position, error.Message));
    }

    [Fact]
    public void Parse_Should_InterpretOpeningBrace_AfterBackslash()
    {
        // act
        var parts = ApolloTemplateParser.Parse("\\{$args.id}", ConnectVersion.V04);

        // assert
        Assert.Collection(parts,
            part => Assert.Equal(new ApolloTemplateLiteral(0, 1, "\\"), part),
            part => Assert.Equal("$args.id", Assert.IsType<ApolloTemplateExpression>(part).Text));
    }

    [Fact]
    public void Parse_Should_RejectUnsupportedVersion_When_TemplateIsLiteral()
    {
        // act & assert
        Assert.Throws<NotSupportedException>(
            () => ApolloTemplateParser.Parse("literal", (ConnectVersion)123));
    }

    [Fact]
    public void Parse_Should_ReportUnterminatedStringAtTemplateOffset()
    {
        // act
        var error = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloTemplateParser.Parse("x\n{$args.\"unterminated}", ConnectVersion.V04));

        // assert
        Assert.Equal((9, 2, 8, "The string is not terminated."),
            (error.Position, error.Line, error.Column, error.Message));
    }

    [Fact]
    public void Parse_Should_UseV02_When_LinkIsV01()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema @link(url: "https://specs.apollo.dev/connect/v0.1") { query: Query }
            type Query { ping: String }
            """);
        var found = ConnectLink.TryRead(schema, new CompositionLog(), out var link);

        // act
        var parts = ApolloTemplateParser.Parse("{$args.id}", link!.Version);

        // assert
        Assert.True(found);
        var part = Assert.IsType<ApolloTemplateExpression>(Assert.Single(parts));
        Assert.Equal(ConnectVersion.V02, part.Mapping.Version);
    }
}
