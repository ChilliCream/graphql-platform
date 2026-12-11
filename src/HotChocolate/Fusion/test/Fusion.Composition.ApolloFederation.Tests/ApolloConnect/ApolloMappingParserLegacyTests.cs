using HotChocolate.Fusion.ApolloConnect.Mapping;

namespace HotChocolate.Fusion.ApolloConnect;

public sealed class ApolloMappingParserLegacyTests
{
    // key lookups

    [Theory]
    [InlineData("V02")]
    [InlineData("V03")]
    public void Parse_Should_ReadKeyLookups_When_AliasValuesAreLiterals(string version)
    {
        // arrange
        const string text = """code: "USD" flag: true none: null""";

        // act
        var document = ApolloMappingParser.Parse(text, Enum.Parse<ConnectVersion>(version));

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              AliasedValue code
                Path
                  Key "USD"
              AliasedValue flag
                Path
                  Key true
              AliasedValue none
                Path
                  Key null
            """);
    }

    [Fact]
    public void Parse_Should_ReadStringLiteral_When_SameInputIsReadAsV04()
    {
        // act
        var document = ApolloMappingParser.Parse("""code: "USD" """, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              AliasedValue code
                String "USD"
            """);
    }

    [Theory]
    [InlineData("V02")]
    [InlineData("V03")]
    public void Parse_Should_ReadKeyPathWithSelection_When_AliasValueIsQuotedKeyWithSelection(
        string version)
    {
        // arrange
        const string text = """state: "ready" { label }""";

        // act
        var document = ApolloMappingParser.Parse(text, Enum.Parse<ConnectVersion>(version));

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              AliasedValue state
                Path
                  Key "ready"
                  Selection
                    Field label
                      Path
                        Key label
            """);
    }

    // entries

    [Theory]
    [InlineData("V02")]
    [InlineData("V03")]
    public void Parse_Should_ReadItems_When_ItemsUseTheNamedForms(string version)
    {
        // arrange
        const string text =
            """
            id
            name: title
            owner { id }
            full: user.name
            user.address { city }
            group: { id }
            """;

        // act
        var document = ApolloMappingParser.Parse(text, Enum.Parse<ConnectVersion>(version));

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              Field id
                Path
                  Key id
              AliasedValue name
                Path
                  Key title
              Field owner
                Path
                  Key owner
                  Selection
                    Field id
                      Path
                        Key id
              AliasedValue full
                Path
                  Key user
                  KeyStep name
              ImplicitSpread
                Path
                  Key user
                  KeyStep address
                  Selection
                    Field city
                      Path
                        Key city
              AliasedGroup group
                Field id
                  Path
                    Key id
            """);
    }

    [Theory]
    [InlineData("V02")]
    [InlineData("V03")]
    public void Parse_Should_ReadValuePath_When_MappingIsOneUnnamedPath(string version)
    {
        // act
        var document = ApolloMappingParser.Parse(
            "$.user.address",
            Enum.Parse<ConnectVersion>(version));

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Path
                Variable $
                KeyStep user
                KeyStep address
            """);
    }

    [Theory]
    [InlineData("V02")]
    [InlineData("V03")]
    public void Parse_Should_ReadSelection_When_MappingIsOneKey(string version)
    {
        // act
        var document = ApolloMappingParser.Parse("a", Enum.Parse<ConnectVersion>(version));

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              Field a
                Path
                  Key a
            """);
    }

    [Theory]
    [InlineData("V02")]
    [InlineData("V03")]
    public void Parse_Should_ReadQuotedKeyAsField_When_MappingIsOneString(string version)
    {
        // act
        var document = ApolloMappingParser.Parse("\"a b\"", Enum.Parse<ConnectVersion>(version));

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              Field a b
                Path
                  Key "a b"
            """);
    }

    // version differences

    [Fact]
    public void Parse_Should_Throw_When_V02PathHasPostfixQuestionMark()
    {
        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse("a?.b", ConnectVersion.V02));

        // assert
        Assert.Equal("Unexpected character '?'.", exception.Message);
        Assert.Equal(1, exception.Line);
        Assert.Equal(2, exception.Column);
    }

    [Fact]
    public void Parse_Should_ReadOptionalStep_When_V03PathHasPostfixQuestionMark()
    {
        // act
        var document = ApolloMappingParser.Parse("a?.b", ConnectVersion.V03);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Path
                Key a
                Optional ?
                KeyStep b
            """);
    }

    [Fact]
    public void Parse_Should_ReadOptionalField_When_V03MappingIsKeyWithQuestionMark()
    {
        // act
        var document = ApolloMappingParser.Parse("a? { b }", ConnectVersion.V03);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              Field a
                Path
                  Key a
                  Optional ?
                  Selection
                    Field b
                      Path
                        Key b
            """);
    }

    [Fact]
    public void Parse_Should_ReadChain_When_V03ExpressionJoinsOperandsWithOneOperator()
    {
        // act
        var document = ApolloMappingParser.Parse(
            "value: $(a ?? b? ?? $args.c)",
            ConnectVersion.V03);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              AliasedValue value
                Path
                  Expression $( )
                    Operator ??
                      Path
                        Key a
                      Path
                        Key b
                        Optional ?
                      Path
                        Variable $args
                        KeyStep c
            """);
    }

    [Fact]
    public void Parse_Should_Throw_When_V02ExpressionContainsChain()
    {
        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse("value: $($.a ?? $.b)", ConnectVersion.V02));

        // assert
        Assert.Equal("Expected ')'.", exception.Message);
        Assert.Equal(1, exception.Line);
        Assert.Equal(14, exception.Column);
    }

    [Fact]
    public void Parse_Should_ReadSingleKeys_When_V03ExpressionContainsKeyPaths()
    {
        // act
        var document = ApolloMappingParser.Parse("$(a)", ConnectVersion.V03);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Path
                Expression $( )
                  Path
                    Key a
            """);
    }

    [Theory]
    [InlineData("$(a)", 3)]
    [InlineData("$.a->add(b)", 10)]
    [InlineData("""$("a" { b })""", 3)]
    [InlineData("x: $([$.a, b])", 12)]
    public void Parse_Should_Throw_When_V02ExpressionContainsSingleKey(string text, int column)
    {
        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse(text, ConnectVersion.V02));

        // assert
        Assert.Equal(
            "A single key must be written as '$.key' outside of a selection before connect v0.3.",
            exception.Message);
        Assert.Equal(column, exception.Column);
    }

    [Theory]
    [InlineData("V02")]
    [InlineData("V03")]
    public void Parse_Should_Throw_When_MappingIsChainWithoutWrapper(string version)
    {
        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse(
                "a ?? b ?! c",
                Enum.Parse<ConnectVersion>(version)));

        // assert
        Assert.Equal("Unexpected character '?'.", exception.Message);
        Assert.Equal(3, exception.Column);
    }

    [Fact]
    public void Parse_Should_Throw_When_V03ChainMixesOperators()
    {
        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse("x: $(a ?? b ?! c)", ConnectVersion.V03));

        // assert
        Assert.Equal(
            "The operators '??' and '?!' cannot be mixed in one chain. Wrap one chain in '$( )'.",
            exception.Message);
        Assert.Equal(13, exception.Column);
    }

    [Fact]
    public void Parse_Should_Throw_When_V03AliasValueIsChain()
    {
        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse("x: a ?? b", ConnectVersion.V03));

        // assert
        Assert.Equal("Unexpected character '?'.", exception.Message);
        Assert.Equal(6, exception.Column);
    }

    [Theory]
    [InlineData("V02")]
    [InlineData("V03")]
    public void Parse_Should_Throw_When_AliasValueIsNotAPath(string version)
    {
        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse("x: 1", Enum.Parse<ConnectVersion>(version)));

        // assert
        Assert.Equal("Expected a path after 'x:'.", exception.Message);
        Assert.Equal(4, exception.Column);
    }

    [Theory]
    [InlineData("V02", "id, name", 3, "Unexpected character ','.")]
    [InlineData("V03", "id, name", 3, "Unexpected character ','.")]
    [InlineData("V02", "x { a b, c }", 8, "Expected '}'.")]
    [InlineData("V03", "x { a b, c }", 8, "Expected '}'.")]
    public void Parse_Should_Throw_When_ItemsAreSeparatedByCommas(
        string version,
        string text,
        int column,
        string message)
    {
        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse(text, Enum.Parse<ConnectVersion>(version)));

        // assert
        Assert.Equal(message, exception.Message);
        Assert.Equal(column, exception.Column);
    }

    [Theory]
    [InlineData("V02", "...a")]
    [InlineData("V03", "...a")]
    [InlineData("V02", "x { id ...a }")]
    [InlineData("V03", "x { id ...a }")]
    public void Parse_Should_Throw_When_SpreadIsUsed(string version, string text)
    {
        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse(text, Enum.Parse<ConnectVersion>(version)));

        // assert
        Assert.Equal("The spread '...' requires connect v0.4.", exception.Message);
    }

    [Fact]
    public void Parse_Should_Throw_When_V02NestedSelectionHasUnnamedPath()
    {
        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse("x { a.b }", ConnectVersion.V02));

        // assert
        Assert.Equal(
            "A path in a nested selection must start with an alias or end in a selection before connect v0.3.",
            exception.Message);
        Assert.Equal(5, exception.Column);
    }

    [Fact]
    public void Parse_Should_KeepUnnamedPath_When_V03NestedSelectionHasOneUnnamedPath()
    {
        // act
        var document = ApolloMappingParser.Parse("x { a.b }", ConnectVersion.V03);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              Field x
                Path
                  Key x
                  Selection
                    Anonymous
                      Path
                        Key a
                        KeyStep b
            """);
    }

    [Theory]
    [InlineData("V02")]
    [InlineData("V03")]
    public void Parse_Should_Throw_When_UnnamedPathIsNotAlone(string version)
    {
        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse("a.b c", Enum.Parse<ConnectVersion>(version)));

        // assert
        Assert.Equal(
            "A path without an output name must be the only item of its selection.",
            exception.Message);
        Assert.Equal(1, exception.Column);
    }

    // legacy object literals

    [Theory]
    [InlineData("V02")]
    [InlineData("V03")]
    public void Parse_Should_ReadObjectLiteral_When_PropertiesAreSeparatedByCommas(string version)
    {
        // arrange
        const string text = """x: $({ a: 1, "b c": "text", d: $.e, })""";

        // act
        var document = ApolloMappingParser.Parse(text, Enum.Parse<ConnectVersion>(version));

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              AliasedValue x
                Path
                  Expression $( )
                    Object
                      AliasedValue a
                        Number 1
                      AliasedValue "b c"
                        String "text"
                      AliasedValue d
                        Path
                          Variable $
                          KeyStep e
            """);
    }

    [Theory]
    [InlineData("V02", "$({ a: 1 b: 2 })", 10, "Expected ',' or '}'.")]
    [InlineData("V03", "$({ a: 1 b: 2 })", 10, "Expected ',' or '}'.")]
    [InlineData("V02", "$({ a })", 7, "Expected ':' after 'a'.")]
    [InlineData("V03", "$({ a })", 7, "Expected ':' after 'a'.")]
    [InlineData("V02", "$({ , })", 5, "Expected a property or '}'.")]
    [InlineData("V03", "$({ a: })", 8, "Expected a value after 'a:'.")]
    public void Parse_Should_Throw_When_ObjectLiteralIsMalformed(
        string version,
        string text,
        int column,
        string message)
    {
        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse(text, Enum.Parse<ConnectVersion>(version)));

        // assert
        Assert.Equal(message, exception.Message);
        Assert.Equal(column, exception.Column);
    }

    // nesting depth

    [Theory]
    [InlineData("V02", "array")]
    [InlineData("V03", "array")]
    [InlineData("V02", "selection")]
    [InlineData("V03", "selection")]
    [InlineData("V02", "object")]
    [InlineData("V03", "object")]
    public void Parse_Should_Throw_When_NestingDepthExceedsTheLimit(string version, string shape)
    {
        // arrange
        var text = shape switch
        {
            "array" => "$(" + new string('[', 20000),
            "selection" => string.Concat(Enumerable.Repeat("a { ", 20000)),
            _ => "$(" + string.Concat(Enumerable.Repeat("{ a: ", 20000))
        };

        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse(text, Enum.Parse<ConnectVersion>(version)));

        // assert
        Assert.Equal("The mapping exceeds the maximum nesting depth of 64.", exception.Message);
    }

    [Theory]
    [InlineData("V02")]
    [InlineData("V03")]
    public void Parse_Should_Parse_When_NestingDepthIsAtTheLimit(string version)
    {
        // arrange
        var text = string.Concat(Enumerable.Repeat("a { ", 64))
            + "b"
            + new string('}', 64);

        // act
        var document = ApolloMappingParser.Parse(text, Enum.Parse<ConnectVersion>(version));

        // assert
        Assert.Single(document.Selection!.Items);
    }
}
