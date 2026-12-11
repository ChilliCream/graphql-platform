using HotChocolate.Fusion.ApolloConnect.Mapping;

namespace HotChocolate.Fusion.ApolloConnect;

public sealed class ApolloMappingParserV04Tests
{
    // paths

    [Fact]
    public void Parse_Should_ReadPathWithSelection_When_PathStartsWithDollar()
    {
        // arrange
        const string text = "$.items { id total: amount.value }";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Path
                Variable $
                KeyStep items
                Selection
                  Field id
                    Path
                      Key id
                  AliasedValue total
                    Path
                      Key amount
                      KeyStep value
            """);
    }

    [Fact]
    public void Parse_Should_ReadPathHeads_When_PathsStartWithVariableCurrentValueAndWrapper()
    {
        // arrange
        const string text = """[$args.id, @.name, $this."first name", $($args.a).b]""";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Array
                Path
                  Variable $args
                  KeyStep id
                Path
                  CurrentValue @
                  KeyStep name
                Path
                  Variable $this
                  KeyStep "first name"
                Path
                  Expression $( )
                    Path
                      Variable $args
                      KeyStep a
                  KeyStep b
            """);
    }

    [Fact]
    public void Parse_Should_ReadPathOnLiteral_When_NumberIsFollowedByKeyStep()
    {
        // arrange
        const string text = "1.foo";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Path
                Number 1
                KeyStep foo
            """);
    }

    [Fact]
    public void Parse_Should_ReadOptionalSteps_When_PathHasPostfixQuestionMarks()
    {
        // arrange
        const string text = "$.a?.b?";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Path
                Variable $
                KeyStep a
                Optional ?
                KeyStep b
                Optional ?
            """);
    }

    [Fact]
    public void Parse_Should_ContinuePath_When_StepsAreOnFollowingLines()
    {
        // arrange
        const string text =
            """
            $
              .a
              . b
            """;

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Path
                Variable $
                KeyStep a
                KeyStep b
            """);
    }

    [Fact]
    public void Parse_Should_SetLocations_When_ItemIsOnSecondLine()
    {
        // arrange
        const string text = "id\n  name";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        var item = document.Selection!.Items[1];
        Assert.Equal(new ApolloMappingLocation(5, 9, 2, 3), item.Location);
    }

    // selections

    [Fact]
    public void Parse_Should_ReadNamedItem_When_KeyHasSelection()
    {
        // arrange
        const string text = "items { id }";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              Field items
                Path
                  Key items
                  Selection
                    Field id
                      Path
                        Key id
            """);
    }

    [Fact]
    public void Parse_Should_ReadNamedItem_When_MappingIsSingleOptionalKey()
    {
        // arrange
        const string text = "name?";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              Field name
                Path
                  Key name
                  Optional ?
            """);
    }

    [Fact]
    public void Parse_Should_ReadItems_When_ItemsAreSeparatedByCommasWithTrailingComma()
    {
        // arrange
        const string text = "id, name,";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              Field id
                Path
                  Key id
              Field name
                Path
                  Key name
            """);
    }

    [Fact]
    public void Parse_Should_ReadSpreads_When_PathsEndInSelectionOrFollowSpreadOperator()
    {
        // arrange
        const string text = "id $.info { kind } ...$.details";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              Field id
                Path
                  Key id
              ImplicitSpread
                Path
                  Variable $
                  KeyStep info
                  Selection
                    Field kind
                      Path
                        Key kind
              Spread
                Path
                  Variable $
                  KeyStep details
            """);
    }

    [Fact]
    public void Parse_Should_ReadObjectLiteral_When_MappingIsInBraces()
    {
        // arrange
        const string text = "{ id name }";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Object
                Field id
                  Path
                    Key id
                Field name
                  Path
                    Key name
            """);
    }

    [Fact]
    public void Parse_Should_KeepAnonymousItem_When_ItIsAloneInBraces()
    {
        // arrange
        const string text = "wrapper: { $.a.b }";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              AliasedGroup wrapper
                Anonymous
                  Path
                    Variable $
                    KeyStep a
                    KeyStep b
            """);
    }

    // aliases

    [Fact]
    public void Parse_Should_ReadStringLiteral_When_AliasValueIsQuoted()
    {
        // arrange
        const string text = "code: \"USD\"";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              AliasedValue code
                String "USD"
            """);
    }

    [Fact]
    public void Parse_Should_ReadLookup_When_AliasValueIsQuotedKeyStep()
    {
        // arrange
        const string text = "code: $.\"USD\"";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              AliasedValue code
                Path
                  Variable $
                  KeyStep "USD"
            """);
    }

    [Fact]
    public void Parse_Should_ReadOneKey_When_AliasValueStartsWithKeyword()
    {
        // arrange
        const string text = "a: nullable";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              AliasedValue a
                Path
                  Key nullable
            """);
    }

    [Fact]
    public void Parse_Should_ReadKeyPath_When_LiteralIsFollowedBySelection()
    {
        // arrange
        const string text = "state: true { label } kind: \"type\" { name }";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              AliasedValue state
                Path
                  Key true
                  Selection
                    Field label
                      Path
                        Key label
              AliasedValue kind
                Path
                  Key "type"
                  Selection
                    Field name
                      Path
                        Key name
            """);
    }

    [Fact]
    public void Parse_Should_ReadAliasedGroupAndQuotedAlias_When_AliasesAreUsed()
    {
        // arrange
        const string text = "\"first name\": first info: { a b }";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              AliasedValue "first name"
                Path
                  Key first
              AliasedGroup info
                Field a
                  Path
                    Key a
                Field b
                  Path
                    Key b
            """);
    }

    // literals

    [Fact]
    public void Parse_Should_ReadPrimitiveLiterals_When_ArrayContainsThem()
    {
        // arrange
        const string text = """[1, -2, .5, 1., 007, - 3, 1 .5, "x", 'y', true, false, null,]""";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Array
                Number 1
                Number -2
                Number 0.5
                Number 1.0
                Number 7
                Number -3
                Number 1.5
                String "x"
                String "y"
                Boolean true
                Boolean false
                Null
            """);
    }

    [Fact]
    public void Parse_Should_DecodeEscapes_When_StringContainsBackslashes()
    {
        // arrange
        const string text = """'it\'s "a"\n\t'""";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        var value = Assert.IsType<ApolloStringNode>(document.Value);
        Assert.Equal("it's \"a\"\nt", value.Value);
    }

    [Fact]
    public void Parse_Should_ReadNestedLiterals_When_ObjectContainsArrayAndObject()
    {
        // arrange
        const string text = "{ list: [[], {}] nested: { flag: false } }";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Object
                AliasedValue list
                  Array
                    Array
                    Object
                AliasedGroup nested
                  AliasedValue flag
                    Boolean false
            """);
    }

    // methods

    [Fact]
    public void Parse_Should_ReadMethodCalls_When_CallsHaveNoEmptyAndSomeArguments()
    {
        // arrange
        const string text = "$.items->first->slice()->joinNotNull(\",\")";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Path
                Variable $
                KeyStep items
                Method first
                Method slice()
                Method joinNotNull()
                  String ","
            """);
    }

    [Fact]
    public void Parse_Should_ReadExpressionArguments_When_ArgumentsContainPathsAndLiterals()
    {
        // arrange
        const string text = "$.kind->match([\"a\", @.x], [@, $args.fallback],)";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Path
                Variable $
                KeyStep kind
                Method match()
                  Array
                    String "a"
                    Path
                      CurrentValue @
                      KeyStep x
                  Array
                    Path
                      CurrentValue @
                    Path
                      Variable $args
                      KeyStep fallback
            """);
    }

    [Fact]
    public void Parse_Should_ReadObjectArgument_When_MapReturnsObject()
    {
        // arrange
        const string text = "ids: $.items->map({ id: @.id })";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              AliasedValue ids
                Path
                  Variable $
                  KeyStep items
                  Method map()
                    Object
                      AliasedValue id
                        Path
                          CurrentValue @
                          KeyStep id
            """);
    }

    // operators

    [Fact]
    public void Parse_Should_ReadChain_When_OperandsAreJoinedByNullishCoalescing()
    {
        // arrange
        const string text = "$.a ?? $.b? ?? \"none\"";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Operator ??
                Path
                  Variable $
                  KeyStep a
                Path
                  Variable $
                  KeyStep b
                  Optional ?
                String "none"
            """);
    }

    [Fact]
    public void Parse_Should_ReadChain_When_AliasValueUsesMissingCoalescing()
    {
        // arrange
        const string text = "a: b ?! null c";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              AliasedValue a
                Operator ?!
                  Path
                    Key b
                  Null
              Field c
                Path
                  Key c
            """);
    }

    [Fact]
    public void Parse_Should_NestChains_When_ChainIsWrapped()
    {
        // arrange
        const string text = "$($.a ?! $.b) ?? 0";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Value
              Operator ??
                Path
                  Expression $( )
                    Operator ?!
                      Path
                        Variable $
                        KeyStep a
                      Path
                        Variable $
                        KeyStep b
                Number 0
            """);
    }

    // comments

    [Fact]
    public void Parse_Should_SkipComments_When_CommentsSurroundItems()
    {
        // arrange
        const string text =
            """
            # leading comment
            id # trailing comment
            label: "#not a comment"
            # last comment
            """;

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        ApolloMappingTreePrinter.Print(document).MatchInlineSnapshot(
            """
            Selection
              Field id
                Path
                  Key id
              AliasedValue label
                String "#not a comment"
            """);
    }

    [Fact]
    public void Parse_Should_ReturnEmptySelection_When_TextHasOnlyComments()
    {
        // arrange
        const string text = "  # nothing here\n";

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        Assert.Null(document.Value);
        Assert.Empty(document.Selection!.Items);
    }

    // errors

    [Theory]
    [InlineData(
        "{ a b, c }",
        "The items of a selection must either all be separated by commas or none of them.",
        1,
        6)]
    [InlineData(
        "a, b c",
        "The items of a selection must either all be separated by commas or none of them.",
        1,
        6)]
    [InlineData(
        "id\nname,\nother",
        "The items of a selection must either all be separated by commas or none of them.",
        2,
        5)]
    [InlineData(
        "$.a ?? $.b ?! $.c",
        "The operators '??' and '?!' cannot be mixed in one chain. Wrap one chain in '$( )'.",
        1,
        12)]
    [InlineData("1 { a }", "A number literal cannot be followed by a selection set.", 1, 3)]
    [InlineData("[1] { a }", "An array literal cannot be followed by a selection set.", 1, 5)]
    [InlineData("\"abc", "The string is not terminated.", 1, 1)]
    [InlineData("$.", "Expected a key after '.'.", 1, 3)]
    [InlineData("$.a->", "Expected a method name after '->'.", 1, 6)]
    [InlineData("$.a ?? ", "Expected an expression after '??'.", 1, 8)]
    [InlineData("a: ", "Expected a value after 'a:'.", 1, 4)]
    [InlineData("$(", "Expected an expression after '$('.", 1, 3)]
    [InlineData("[1 2]", "Expected ',' or ']'.", 1, 4)]
    [InlineData("{ a ", "Expected '}'.", 1, 5)]
    [InlineData("{ a: 1 ...b }", "Expected a key after '.'.", 1, 10)]
    [InlineData("copy: { code: 4 }.code", "Unexpected character '.'.", 1, 18)]
    [InlineData(
        "$.a b",
        "A path without an output name must be the only item of its selection.",
        1,
        1)]
    public void Parse_Should_Throw_When_MappingIsInvalid(
        string text,
        string message,
        int line,
        int column)
    {
        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse(text, ConnectVersion.V04));

        // assert
        Assert.Equal(message, exception.Message);
        Assert.Equal(line, exception.Line);
        Assert.Equal(column, exception.Column);
    }

    [Fact]
    public void Parse_Should_Parse_When_NestingDepthIsAtTheLimit()
    {
        // arrange
        var text = new string('[', 64) + new string(']', 64);

        // act
        var document = ApolloMappingParser.Parse(text, ConnectVersion.V04);

        // assert
        Assert.Equal(0, document.Location.Start);
        Assert.Equal(128, document.Location.End);
    }

    [Fact]
    public void Parse_Should_Throw_When_NestingDepthExceedsTheLimit()
    {
        // arrange
        var text = new string('[', 65) + new string(']', 65);

        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse(text, ConnectVersion.V04));

        // assert
        Assert.Equal("The mapping exceeds the maximum nesting depth of 64.", exception.Message);
    }

    [Fact]
    public void Parse_Should_Throw_When_DeeplyNestedMappingWouldOverflowTheStack()
    {
        // arrange
        var text = new string('[', 20000);

        // act
        var exception = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingParser.Parse(text, ConnectVersion.V04));

        // assert
        Assert.Equal("The mapping exceeds the maximum nesting depth of 64.", exception.Message);
    }

    [Fact]
    public void Parse_Should_ThrowNotSupported_When_VersionIsNotV04()
    {
        // act
        var exception = Assert.Throws<NotSupportedException>(
            () => ApolloMappingParser.Parse("id", ConnectVersion.V03));

        // assert
        Assert.Equal(
            "The mapping language of the connect version 'V03' is not supported.",
            exception.Message);
    }
}
