namespace HotChocolate.Fusion.Language;

public sealed class FieldSelectionMapParserTests
{
    [Fact]
    public void Parse_PathSegmentSingleFieldName_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser("field1");

        // act
        var selectedValueNode = parser.Parse();

        // assert
        selectedValueNode.MatchSnapshot();
    }

    [Fact]
    public void Parse_PathSegmentNestedFieldName_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser("field1.field2");

        // act
        var selectedValueNode = parser.Parse();

        // assert
        selectedValueNode.MatchSnapshot();
    }

    [Fact]
    public void Parse_PathSegmentWithTypeName_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser("field1<Type1>.field2");

        // act
        var selectedValueNode = parser.Parse();

        // assert
        selectedValueNode.MatchSnapshot();
    }

    [Fact]
    public void Parse_PathSegmentWithTwoTypeNames_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser("field1<Type1>.field2<Type2>.field3");

        // act
        var selectedValueNode = parser.Parse();

        // assert
        selectedValueNode.MatchSnapshot();
    }

    [Fact]
    public void Parse_PathSegmentWithTypeNameNoNestedField_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act() => new FieldSelectionMapParser("field1<Type1>").Parse();

        // assert
        Assert.Equal(
            "Expected a 'Period'-token, but found a 'EndOfFile'-token.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_PathWithTypeName_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser("<Type1>.field1");

        // act
        var selectedValueNode = parser.Parse();

        // assert
        selectedValueNode.MatchSnapshot();
    }

    [Theory]
    // https://graphql.github.io/graphql-federation-spec/draft/#sec-Path
    [InlineData("book.title")]
    [InlineData("mediaById<Book>.isbn")]
    public void ParseAndPrint_PathValidExamples_Matches(string sourceText)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(sourceText, result);
    }

    [Theory]
    // https://github.com/graphql/graphql-federation-spec/pull/241
    [InlineData("$userContext.userCurrency.isoCode")]
    [InlineData("$account<User>.locale | $account<Organization>.defaultLocale")]
    [InlineData("{ currency: $userContext.userCurrency.isoCode, rate: exchange.rate }")]
    public void ParseAndPrint_ContextPath_Matches(string sourceText)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(sourceText, result);
    }

    [Fact]
    public void Parse_ContextPath_ProducesContextNameAndPathSegment()
    {
        // arrange
        var parser = new FieldSelectionMapParser("$userContext.userCurrency.isoCode");

        // act
        var node = Assert.IsType<PathNode>(parser.Parse());

        // assert
        Assert.Equal("userContext", node.ContextName?.Value);
        Assert.Null(node.TypeName);
        Assert.Equal("userCurrency", node.PathSegment.FieldName.Value);
        Assert.Equal("isoCode", node.PathSegment.PathSegment?.FieldName.Value);
    }

    [Fact]
    public void Parse_ContextPathWithTypeName_KeepsTypeNameSeparateFromContextName()
    {
        // arrange
        var parser = new FieldSelectionMapParser("$account<User>.locale");

        // act
        var node = Assert.IsType<PathNode>(parser.Parse());

        // assert
        Assert.Equal("account", node.ContextName?.Value);
        Assert.Equal("User", node.TypeName?.Value);
        Assert.Equal("locale", node.PathSegment.FieldName.Value);
    }

    [Fact]
    public void Parse_PathWithoutContext_HasNoContextName()
    {
        // arrange
        var parser = new FieldSelectionMapParser("<User>.locale");

        // act
        var node = Assert.IsType<PathNode>(parser.Parse());

        // assert
        Assert.Null(node.ContextName);
    }

    [Theory]
    [InlineData("$")]
    [InlineData("$ctx")]
    [InlineData("$.a")]
    [InlineData("$ctx<User>")]
    [InlineData("$ctx.")]
    [InlineData("$ctx.{ a }")]
    [InlineData("a.$ctx.b")]
    public void Parse_InvalidContextPath_ThrowsSyntaxException(string sourceText)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Throws<FieldSelectionMapSyntaxException>(Act);
    }

    [Theory]
    [InlineData("""price(currency: "USD")""")]
    [InlineData("""category.averagePrice(currency: "USD")""")]
    [InlineData("""{ averagePrice: category.averagePrice(currency: "USD") }""")]
    public void ParseAndPrint_PathWithArguments_Matches(string sourceText)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(sourceText, result);
    }

    [Fact]
    public void Parse_PathWithTypeNameNoPathSegment_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act() => new FieldSelectionMapParser("<Type1>").Parse();

        // assert
        Assert.Equal(
            "Expected a 'Period'-token, but found a 'EndOfFile'-token.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_RootList_Valid()
    {
        // arrange
        string[] sources =
        [
            "[{ id name }]",
            "[id]",
            "[[{ id }]]",
            "[{ id }] | items[{ id }]",
            "items[id] | [id]",
            "[id] ?? items[id]",
            "items[id] ?? [id] | [name]"
        ];

        // act
        var printed = sources.Select(source => FieldSelectionMapParser.Parse(source).Print(indented: false)).ToArray();

        // assert
        printed.MatchInlineSnapshots(
        [
            "[{ id, name }]",
            "[id]",
            "[[{ id }]]",
            "[{ id }] | items[{ id }]",
            "items[id] | [id]",
            "[id] ?? items[id]",
            "items[id] ?? [id] | [name]"
        ]);
    }

    [Theory]
    [InlineData("{ a: [{ id }] }")]
    [InlineData("{ a: b | [id] }")]
    [InlineData("{ a: b ?? [id] }")]
    [InlineData("items[[id] | [name]]")]
    [InlineData("a->f(x => [id])")]
    [InlineData("a->f([{ id }])")]
    [InlineData("[]")]
    [InlineData("[id, name]")]
    public void Parse_RootList_Invalid(string sourceText)
    {
        // act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Throws<FieldSelectionMapSyntaxException>(Act);
    }

    [Fact]
    public void Parse_RootList_Should_ProduceNestedListNodes()
    {
        // act
        var node = new FieldSelectionMapParser("[[id]]").Parse();

        // assert
        var outer = Assert.IsType<ListValueSelectionNode>(node);
        var inner = Assert.IsType<ListValueSelectionNode>(outer.ElementSelection);
        Assert.IsType<PathNode>(inner.ElementSelection);
    }

    [Fact]
    public void Parse_SelectedListValue_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser("field1[field2]");

        // act
        var selectedValueNode = parser.Parse();

        // assert
        selectedValueNode.MatchSnapshot();
    }

    [Theory]
    // https://graphql.github.io/graphql-federation-spec/draft/#sec-SelectedListValue
    [InlineData("parts[id]")]
    [InlineData("parts[{ id, name }]")]
    [InlineData("parts[[{ id, name }]]")]
    [InlineData("{ coordinates: coordinates[{ lat: x, lon: y }] }")]
    public void ParseAndPrint_SelectedListValueValidExamples_Matches(string sourceText)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(sourceText, result);
    }

    [Theory]
    // https://graphql.github.io/graphql-federation-spec/draft/#sec-SelectedListValue
    [InlineData("parts[id, name]")]
    public void Parse_SelectedListValueInvalidExamples_ThrowsSyntaxException(string sourceText)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            "Expected a 'RightSquareBracket'-token, but found a 'Name'-token.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_SelectedObjectValue_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser("{ field1: field1 }");

        // act
        var selectedValueNode = parser.Parse();

        // assert
        selectedValueNode.MatchSnapshot();
    }

    [Fact]
    public void Parse_SelectedObjectValueNoSelectedValue_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser("{ field1 }");

        // act
        var selectedValueNode = parser.Parse();

        // assert
        selectedValueNode.MatchSnapshot();
    }

    [Fact]
    public void Parse_SelectedObjectValueMultipleFieldsNoSelectedValue_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser("{ field1, field2 }");

        // act
        var selectedValueNode = parser.Parse();

        // assert
        selectedValueNode.MatchSnapshot();
    }

    [Theory]
    // https://graphql.github.io/graphql-federation-spec/draft/#sec-SelectedObjectValue
    [InlineData("dimension.{ size, weight }")]
    [InlineData("{ size: dimensions.size, weight: dimensions.weight }")]
    // a path segment carrying arguments immediately before a "." object selection
    [InlineData("a(x: 1).{ b }")]
    public void ParseAndPrint_SelectedObjectValueValidExamples_Matches(string sourceText)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(sourceText, result);
    }

    [Fact]
    public void Parse_SelectedValueMultiplePaths_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser("field1<Type1>.field2 | field1<Type2>.field2");

        // act
        var selectedValueNode = parser.Parse();

        // assert
        selectedValueNode.MatchSnapshot();
    }

    [Fact]
    public void Parse_SelectedValueMultipleSelectedObjectValues_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser("{ field1: field1 } | { field2: field2 }");

        // act
        var selectedValueNode = parser.Parse();

        // assert
        selectedValueNode.MatchSnapshot();
    }

    [Fact]
    public void Parse_SelectedValueMultipleSelectedObjectValuesNested_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser(
            "{ nested: { field1: field1 } | { field2: field2 } }");

        // act
        var selectedValueNode = parser.Parse();

        // assert
        selectedValueNode.MatchSnapshot();
    }

    [Theory]
    // https://graphql.github.io/graphql-federation-spec/draft/#sec-SelectedValue
    [InlineData("mediaById<Book>.title | mediaById<Movie>.movieTitle")]
    [InlineData("{ movieId: <Movie>.id } | { productId: <Product>.id }")]
    [InlineData("{ nested: { movieId: <Movie>.id } | { productId: <Product>.id } }")]
    public void ParseAndPrint_SelectedValueValidExamples_Matches(string sourceText)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(sourceText, result);
    }

    [Fact]
    public void Parse_FieldWithArgument_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser("width(unit: IMPERIAL)");

        // act
        var selectedValueNode = parser.Parse();

        // assert
        selectedValueNode.MatchSnapshot();
    }

    [Theory]
    // int
    [InlineData("f(a: 1)")]
    [InlineData("f(a: 0)")]
    [InlineData("f(a: -1)")]
    [InlineData("f(a: -0)")]
    // float
    [InlineData("f(a: 1.5)")]
    [InlineData("f(a: -1.5)")]
    [InlineData("f(a: 1.0)")]
    [InlineData("f(a: 1e3)")]
    [InlineData("f(a: 1.5e3)")]
    [InlineData("f(a: 1.5e-3)")]
    [InlineData("f(a: -1.5E+3)")]
    // string (escaping is idempotent, so these round-trip byte-for-byte)
    [InlineData("f(a: \"x\")")]
    [InlineData("f(a: \"\")")]
    [InlineData("f(a: \"with \\\"quote\\\"\")")]
    [InlineData("f(a: \"tab\\tnl\\n\")")]
    [InlineData("f(a: \"A\")")]
    [InlineData("f(a: \"a\\\\b\")")]
    // boolean / null
    [InlineData("f(a: true)")]
    [InlineData("f(a: false)")]
    [InlineData("f(a: null)")]
    // enum
    [InlineData("f(a: ENUM_VALUE)")]
    // list
    [InlineData("f(a: [])")]
    [InlineData("f(a: [1])")]
    [InlineData("f(a: [1, 2, 3])")]
    [InlineData("f(a: [[1], [2, 3]])")]
    [InlineData("f(a: [1, \"x\", true, null, E])")]
    [InlineData("f(a: [{ a: 1 }, { a: 2 }])")]
    // object
    [InlineData("f(a: {})")]
    [InlineData("f(a: { a: 1 })")]
    [InlineData("f(a: { a: 1, b: \"x\", c: true })")]
    [InlineData("f(a: { a: { b: { c: 1 } } })")]
    [InlineData("f(a: { a: [1, 2], b: { c: E } })")]
    public void ParseAndPrint_ArgumentValueKinds_Matches(string sourceText)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(sourceText, result);
    }

    [Theory]
    // multiple args
    [InlineData("f(a: 1, b: 2, c: \"x\")")]
    // path terminal segment
    [InlineData("width(unit: IMPERIAL)")]
    // path intermediate segment
    [InlineData("packaging(material: BOX).weight")]
    // multiple segments with args
    [InlineData("a(x: 1).b(y: 2).c")]
    // args + type narrowing
    [InlineData("field(x: 1)<SomeType>.other")]
    [InlineData("<SomeType>.field(x: 1)")]
    // shorthand object field
    [InlineData("{ width(unit: IMPERIAL) }")]
    // shorthand in list selection
    [InlineData("dimensions[{ width(unit: IMPERIAL), height(unit: IMPERIAL) }]")]
    // labeled + shorthand mix
    [InlineData("{ a: b(x: 1), c(y: 2) }")]
    // all kinds in one arg list
    [InlineData(
        "f(i: 1, fl: 1.5, s: \"x\", b: true, n: null, e: E, l: [1, 2], "
        + "o: { k: 1 })")]
    // duplicate names are accepted by the parser; name uniqueness is enforced by validation, not syntax.
    [InlineData("f(a: 1, a: 2)")]
    [InlineData("f(o: { k: 1, k: 2 })")]
    public void ParseAndPrint_ArgumentPlacementAndCount_Matches(string sourceText)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(sourceText, result);
    }

    [Theory]
    // full @require example
    [InlineData("{ width: width(unit: IMPERIAL), height: height(unit: IMPERIAL) }")]
    // path + list selection with args at multiple levels (shorthand object field)
    [InlineData("a(x: 1).b[{ c(y: 2) }]")]
    // choice with args in branches
    [InlineData("a(x: 1) | b(y: 2)")]
    // deeply nested object selection carrying argument-bearing shorthand fields
    [InlineData("{ outer: { inner: { width(unit: IMPERIAL) } } }")]
    public void ParseAndPrint_ArgumentsWithSelectionMapConstructs_Matches(string sourceText)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(sourceText, result);
    }

    [Theory]
    // Arguments are only valid on the shorthand object field form ("Name Arguments?"),
    // not on a field that also selects an explicit value ("Name : SelectedValue").
    [InlineData("{ a(x: 1): b }")]
    [InlineData("a(x: 1).b[{ c(y: 2): d }]")]
    public void Parse_ArgumentsOnObjectFieldWithValue_ThrowsSyntaxException(string sourceText)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            "Arguments are not allowed on an object field that selects an explicit value.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    // Arguments must come before the type condition, so a `(` after `<Type>` is rejected.
    [InlineData("field1<Type1>(x: 1).field2")]
    [InlineData("<Type1>(x: 1).field1")]
    public void Parse_ArgumentsAfterTypeCondition_ThrowsSyntaxException(string sourceText)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            "Expected a 'Period'-token, but found a 'LeftParenthesis'-token.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    // empty Arguments must NOT render "()"
    [InlineData("field")]
    [InlineData("{ a }")]
    [InlineData("{ a: b }")]
    public void ParseAndPrint_NoArguments_DoesNotRenderParentheses(string sourceText)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(sourceText, result);
    }

    [Fact]
    public void Parse_BooleanAndNullKeywords_ParseToBooleanAndNullNodes()
    {
        // arrange
        var trueNode = (PathNode)new FieldSelectionMapParser("f(a: true)").Parse();
        var falseNode = (PathNode)new FieldSelectionMapParser("f(a: false)").Parse();
        var nullNode = (PathNode)new FieldSelectionMapParser("f(a: null)").Parse();
        var enumNode = (PathNode)new FieldSelectionMapParser("f(a: TRUEISH)").Parse();

        // act
        var trueValue = trueNode.PathSegment.Arguments[0].Value;
        var falseValue = falseNode.PathSegment.Arguments[0].Value;
        var nullValue = nullNode.PathSegment.Arguments[0].Value;
        var enumValue = enumNode.PathSegment.Arguments[0].Value;

        // assert
        Assert.Multiple(
            () => Assert.Equal(FieldSelectionMapSyntaxKind.BooleanValue, trueValue.Kind),
            () => Assert.Equal(FieldSelectionMapSyntaxKind.BooleanValue, falseValue.Kind),
            () => Assert.Equal(FieldSelectionMapSyntaxKind.NullValue, nullValue.Kind),
            () => Assert.Equal(FieldSelectionMapSyntaxKind.EnumValue, enumValue.Kind));
    }

    [Theory]
    // An escape-bearing string is canonicalized to its escaped double-quoted form on print.
    // \uXXXX escape decodes then re-emits the literal character (printable)
    [InlineData("f(a: \"\\u0041\")", "f(a: \"A\")")]
    [InlineData("f(a: \"\\u20AC\")", "f(a: \"€\")")]
    // Commas between arguments are insignificant whitespace, so the printed form normalizes
    // both the missing-comma and the doubled-comma input to a single comma separator.
    [InlineData("f(a: 1 b: 2)", "f(a: 1, b: 2)")]
    [InlineData("f(a: 1,, b: 2)", "f(a: 1, b: 2)")]
    public void ParseAndPrint_CanonicalizesValue_Matches(string sourceText, string expected)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(expected, result);
    }

    [Theory]
    // Block strings are printed in HotChocolate's multi-line triple-quote layout (real newlines),
    // even in compact mode. Newlines are normalized to \n so the assertion is platform-agnostic.
    [InlineData("f(a: \"\"\"x\"\"\")", "f(a: \"\"\"\nx\n\"\"\")")]
    [InlineData(
        "f(a: \"\"\"has \"quote\" inside\"\"\")",
        "f(a: \"\"\"\nhas \"quote\" inside\n\"\"\")")]
    [InlineData("f(a: \"\"\"multi\nline\"\"\")", "f(a: \"\"\"\nmulti\nline\n\"\"\")")]
    public void ParseAndPrint_BlockString_PrintsHotChocolateLayout(
        string sourceText,
        string expected)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText)
            .Parse()
            .Print(indented: false)
            .Replace("\r\n", "\n");

        // assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public void ParseAndPrint_BlockStringWithCommonIndent_DedentsThenPrintsLayout()
    {
        // arrange
        // a block string whose lines after the first share a common indentation.
        const string sourceText =
            "f(a: \"\"\"\n    first line\n    second line\n\"\"\")";

        // act
        var result = new FieldSelectionMapParser(sourceText)
            .Parse()
            .Print(indented: false)
            .Replace("\r\n", "\n");

        // assert
        // the common indentation and blank edge lines are removed on parse, then re-emitted.
        Assert.Equal("f(a: \"\"\"\nfirst line\nsecond line\n\"\"\")", result);
    }

    [Fact]
    public void ParseAndPrint_BlockStringInList_EmbedsBlockLayout()
    {
        // arrange
        const string sourceText = "f(a: [\"\"\"x\"\"\", \"\"\"y\"\"\"])";

        // act
        var result = new FieldSelectionMapParser(sourceText)
            .Parse()
            .Print(indented: false)
            .Replace("\r\n", "\n");

        // assert
        // the Fusion serializer has a single flat layout for constant lists, so the block
        // strings are embedded within it. They parse back because newlines are insignificant
        // whitespace between tokens.
        Assert.Equal("f(a: [\"\"\"\nx\n\"\"\", \"\"\"\ny\n\"\"\"])", result);
    }

    [Theory]
    [InlineData("f(a: \"\"\"x\"\"\")")]
    [InlineData("f(a: \"\"\"multi\nline\"\"\")")]
    [InlineData("f(a: \"\"\"has \"quote\" inside\"\"\")")]
    [InlineData("f(a: [\"\"\"x\"\"\", \"\"\"y\"\"\"])")]
    [InlineData("f(a: { k: \"\"\"x\"\"\" })")]
    public void ParseAndPrint_BlockString_RoundTripsSemantically(string sourceText)
    {
        // arrange
        var firstValue = ParseArgumentValue(sourceText);

        // act
        var printed = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);
        var secondValue = ParseArgumentValue(printed);

        // assert
        // round-trip is semantic, the decoded value survives parse -> print -> parse.
        var first = Assert.IsType<StringValueNode>(FirstStringValue(firstValue));
        var second = Assert.IsType<StringValueNode>(FirstStringValue(secondValue));
        Assert.Equal(first.Value, second.Value);
    }

    private static IValueNode FirstStringValue(IValueNode value)
    {
        return value switch
        {
            ListValueNode list => list.Items[0],
            ObjectValueNode obj => obj.Fields[0].Value,
            _ => value
        };
    }

    [Theory]
    [InlineData("f(a: \"tab\\tnl\\n\")", "tab\tnl\n")]
    [InlineData("f(a: \"with \\\"quote\\\"\")", "with \"quote\"")]
    [InlineData("f(a: \"a\\\\b\")", "a\\b")]
    [InlineData("f(a: \"a\\/b\")", "a/b")]
    [InlineData("f(a: \"\\b\\f\\n\\r\\t\")", "\b\f\n\r\t")]
    [InlineData("f(a: \"\\u0041\")", "A")]
    [InlineData("f(a: \"\\u20AC\")", "€")]
    // surrogate pair arrives as two consecutive \u escapes and is reassembled into the emoji
    [InlineData("f(a: \"\\uD83D\\uDE00\")", "😀")]
    public void ParseStringValue_DecodesEscapesAndUnicode_ValueMatches(
        string sourceText,
        string expectedValue)
    {
        // arrange & act
        var value = ParseArgumentValue(sourceText);

        // assert
        var stringValue = Assert.IsType<StringValueNode>(value);
        Assert.Equal(expectedValue, stringValue.Value);
    }

    [Theory]
    [InlineData("f(a: \"a\\qb\")")]
    [InlineData("f(a: \"a\\u12\")")]
    [InlineData("f(a: \"a\\uZZZZ\")")]
    public void ParseStringValue_InvalidEscape_ThrowsSyntaxException(string sourceText)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Throws<FieldSelectionMapSyntaxException>(Act);
    }

    [Theory]
    // A high surrogate must be immediately followed by a \u low surrogate, and a low surrogate
    // may not appear on its own. An unpaired surrogate is rejected rather than passed through.
    [InlineData("f(a: \"\\uD800\")")]
    [InlineData("f(a: \"\\uDC00\")")]
    [InlineData("f(a: \"\\uD800\\uD800\")")]
    [InlineData("f(a: \"\\uD800x\")")]
    // NumberStyles.HexNumber would tolerate whitespace inside the four-digit slice, so a space in
    // place of a hex digit must be rejected (the trailing char keeps the slice four chars long).
    [InlineData("f(a: \"\\u 041\")")]
    [InlineData("f(a: \"\\u041 \")")]
    public void ParseStringValue_InvalidUnicodeEscape_ThrowsSyntaxException(string sourceText)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            "Invalid Unicode escape sequence.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void ParseStringValue_ValidSurrogatePair_DecodesToEmoji()
    {
        // arrange
        // a code point outside the BMP arrives as a high/low \u surrogate pair.
        const string sourceText = "f(a: \"\\uD83D\\uDE00\")";

        // act
        var value = ParseArgumentValue(sourceText);

        // assert
        var stringValue = Assert.IsType<StringValueNode>(value);
        Assert.Equal("😀", stringValue.Value);
    }

    [Fact]
    public void ParseBlockString_RemovesCommonIndentAndBlankLines_ValueMatches()
    {
        // arrange
        // first line has no indent, the following lines share four leading spaces.
        const string sourceText =
            "f(a: \"\"\"\n    block string uses\n    common indentation\n\"\"\")";

        // act
        var value = ParseArgumentValue(sourceText);

        // assert
        var stringValue = Assert.IsType<StringValueNode>(value);
        Assert.Equal("block string uses\ncommon indentation", stringValue.Value);
    }

    [Theory]
    [InlineData("\n    abc\n  \n", "abc")]
    [InlineData("\n   \nabc", "abc")]
    [InlineData("\n    a\n  \n    b\n", "a\n\nb")]
    public void ParseBlockString_Should_IgnoreWhitespaceOnlyLines_When_Dedenting(
        string blockContent,
        string expectedValue)
    {
        // arrange
        var sourceText = $"f(a: \"\"\"{blockContent}\"\"\")";

        // act
        var value = ParseArgumentValue(sourceText);

        // assert
        var stringValue = Assert.IsType<StringValueNode>(value);
        Assert.Equal(expectedValue, stringValue.Value);
    }

    [Fact]
    public void ParseAndPrint_Should_KeepEdgeWhitespace_When_BlockStringIsSingleLine()
    {
        // arrange
        const string sourceText = "f(a: \"\"\"  x  \"\"\")";

        // act
        var value = ParseArgumentValue(sourceText);
        var printed = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal("  x  ", Assert.IsType<StringValueNode>(value).Value);
        Assert.Equal(sourceText, printed);
    }

    [Fact]
    public void Print_Should_PrintBlockStringsThatParseToTheSameValue_When_ValuesHaveUpToSixCharacters()
    {
        // arrange
        var values = CreateStrings(" \t\n\ra\"\\", maxLength: 6);

        // act
        var failingValues = values.Where(value => !RoundTrips(value)).ToList();

        // assert
        Assert.Empty(failingValues);
    }

    [Theory]
    [InlineData("a\u0001b", false, "\"a\\u0001b\"")]
    [InlineData("a\u001Fb", true, "\"a\\u001Fb\"")]
    [InlineData("a\u007Fb", true, "\"a\\u007Fb\"")]
    public void Print_Should_EscapeControlCharacters_When_StringContainsThem(
        string value,
        bool block,
        string expected)
    {
        // arrange
        var node = new StringValueNode(value, block);

        // act
        var printed = node.ToString();
        var parsed = ParseArgumentValue($"f(a: {printed})");

        // assert
        Assert.Equal(expected, printed);
        Assert.Equal(value, Assert.IsType<StringValueNode>(parsed).Value);
    }

    private static bool RoundTrips(string value)
    {
        var printed = $"f(a: {new StringValueNode(value, block: true)})";

        try
        {
            return Assert.IsType<StringValueNode>(ParseArgumentValue(printed)).Value == value;
        }
        catch (FieldSelectionMapSyntaxException)
        {
            return false;
        }
    }

    private static List<string> CreateStrings(string alphabet, int maxLength)
    {
        var strings = new List<string> { string.Empty };
        var start = 0;

        for (var length = 1; length <= maxLength; length++)
        {
            var end = strings.Count;

            for (var i = start; i < end; i++)
            {
                foreach (var c in alphabet)
                {
                    strings.Add(strings[i] + c);
                }
            }

            start = end;
        }

        return strings;
    }

    [Fact]
    public void ParseBlockString_EscapedTripleQuote_DecodesToLiteralTripleQuote()
    {
        // arrange
        // \""" is the only escape that produces a triple-quote inside a block string.
        const string sourceText = "f(a: \"\"\"a\\\"\"\"b\"\"\")";

        // act
        var value = ParseArgumentValue(sourceText);

        // assert
        var stringValue = Assert.IsType<StringValueNode>(value);
        Assert.Equal("a\"\"\"b", stringValue.Value);
    }

    [Fact]
    public void ParseAndPrint_BlockStringWithEscapedTripleQuote_RoundTripsSemantically()
    {
        // arrange
        const string sourceText = "f(a: \"\"\"a\\\"\"\"b\"\"\")";
        var firstValue = ParseArgumentValue(sourceText);

        // act
        // the printer re-escapes the literal triple-quote as \""", so the value survives a reparse.
        var printed = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);
        var secondValue = ParseArgumentValue(printed);

        // assert
        var first = Assert.IsType<StringValueNode>(firstValue);
        var second = Assert.IsType<StringValueNode>(secondValue);
        Assert.Equal("a\"\"\"b", first.Value);
        Assert.Equal(first.Value, second.Value);
    }

    [Theory]
    [InlineData("a\\\"b")]
    [InlineData("a\\nb")]
    [InlineData("a\\u0041b")]
    public void ParseBlockString_Should_KeepBackslash_When_ItDoesNotEscapeTripleQuote(
        string blockContent)
    {
        // arrange
        var sourceText = $"f(a: \"\"\"{blockContent}\"\"\")";

        // act
        var value = ParseArgumentValue(sourceText);

        // assert
        Assert.Equal(blockContent, Assert.IsType<StringValueNode>(value).Value);
    }

    [Fact]
    public void HandBuiltStringValueNode_WithQuote_RoundTripsThroughPrintAndParse()
    {
        // arrange
        // a node built in code with an unescaped quote in its value.
        var node = new StringValueNode(null, "a\"b", false);

        // act
        var printed = $"f(a: {node})";
        var reparsed = (StringValueNode)ParseArgumentValue(printed);

        // assert
        Assert.Equal("f(a: \"a\\\"b\")", printed);
        Assert.Equal("a\"b", reparsed.Value);
    }

    private static IValueNode ParseArgumentValue(string sourceText)
    {
        var node = (PathNode)new FieldSelectionMapParser(sourceText).Parse();
        return node.PathSegment.Arguments[0].Value;
    }

    [Theory]
    // Parity batch ported from HotChocolate.Language so the FieldSelectionMap decoder produces
    // the same semantic value HC produces for the same input.

    // src/HotChocolate/Language/test/Language.Tests/Parser/Utf8HelperTests.cs
    // Unescape_StandardEscapeChars_OutputIsUnescaped
    [InlineData("f(a: \"hello_123_\\b\")", "hello_123_\b")]
    [InlineData("f(a: \"hello_123_\\f\")", "hello_123_\f")]
    [InlineData("f(a: \"hello_123_\\n\")", "hello_123_\n")]
    [InlineData("f(a: \"hello_123_\\r\")", "hello_123_\r")]
    [InlineData("f(a: \"hello_123_\\t\")", "hello_123_\t")]
    [InlineData("f(a: \"hello_123_\\\"\")", "hello_123_\"")]
    // Unescape_UnicodeEscapeChars_OutputIsUnescaped
    [InlineData("f(a: \"hello_123_\\u0024\")", "hello_123_$")]
    [InlineData("f(a: \"hello_123_\\u00A2\")", "hello_123_¢")]
    [InlineData("f(a: \"hello_123_\\u0939\")", "hello_123_ह")]
    [InlineData("f(a: \"hello_123_\\u20AC\")", "hello_123_€")]
    // Unescape_ForwardSlash / Unescape_BackslashEscape
    [InlineData("f(a: \"path\\/to\\/file\")", "path/to/file")]
    [InlineData("f(a: \"path\\\\to\\\\file\")", "path\\to\\file")]
    // Unescape_SurrogatePair_Emoji
    [InlineData("f(a: \"hello\\uD83D\\uDE00world\")", "hello😀world")]
    // Unescape_ConsecutiveEscapes
    [InlineData("f(a: \"\\n\\r\\t\\b\")", "\n\r\t\b")]
    // Unescape_UnicodeInLongString
    [InlineData(
        "f(a: \"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghij\\u20ACklmnopqrstuvwxyz0123456789\")",
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghij€klmnopqrstuvwxyz0123456789")]
    public void ParseStringValue_DecodesLikeHotChocolate_Matches(
        string sourceText,
        string expectedValue)
    {
        // arrange & act
        var value = ParseArgumentValue(sourceText);

        // assert
        var stringValue = Assert.IsType<StringValueNode>(value);
        Assert.Equal(expectedValue, stringValue.Value);
    }

    [Theory]
    // Block-string dedent parity ported from HotChocolate.Language.
    // src/HotChocolate/Language/test/Language.Tests/Parser/BlockStringHelperTests.cs
    // TrimLeadingEmptyLines
    [InlineData("\n\n\n\nblock string uses ", "block string uses ")]
    // NoTrimNeeded
    [InlineData("foo", "foo")]
    // TrimTrailingEmptyLines
    [InlineData("block string uses \n\n\n\n", "block string uses ")]
    // TrimCommonIndent
    [InlineData(
        "block string uses\n    block string uses",
        "block string uses\nblock string uses")]
    [InlineData(
        "    block string uses\n    block string uses",
        "    block string uses\nblock string uses")]
    [InlineData(
        "    block string uses\n\tblock string uses",
        "    block string uses\nblock string uses")]
    [InlineData(
        "block string uses\n    block string uses\n    block string uses",
        "block string uses\nblock string uses\nblock string uses")]
    // SingleLineSingleChar_Does_Not_Loop
    [InlineData(".", ".")]
    public void ParseBlockString_DedentsLikeHotChocolate_Matches(
        string blockContent,
        string expectedValue)
    {
        // arrange
        var sourceText = $"f(a: \"\"\"{blockContent}\"\"\")";

        // act
        var value = ParseArgumentValue(sourceText);

        // assert
        var stringValue = Assert.IsType<StringValueNode>(value);
        Assert.Equal(expectedValue, stringValue.Value);
    }

    [Theory]
    // variable in every position
    [InlineData("f(a: $var)")]
    [InlineData("f(a: [$x])")]
    [InlineData("f(a: { k: $x })")]
    [InlineData("field($x)")]
    // empty args
    [InlineData("f()")]
    // malformed
    [InlineData("f(a 1)")]
    [InlineData("f(a:)")]
    [InlineData("f(a: \"x)")]
    [InlineData("f(a: 01)")]
    [InlineData("f(a: 1.)")]
    [InlineData("f(a: 1")]
    public void Parse_InvalidArguments_ThrowsSyntaxException(string sourceText)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Throws<FieldSelectionMapSyntaxException>(Act);
    }

    [Fact]
    public void Parse_ArgumentWithVariableValue_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act() => new FieldSelectionMapParser("f(x: $var)").Parse();

        // assert
        Assert.Equal(
            "Unexpected token: 'Dollar'.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_EmptyArgumentList_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act() => new FieldSelectionMapParser("f()").Parse();

        // assert
        Assert.Equal(
            "Unexpected token: 'RightParenthesis'.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_ControlCharacterInString_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act() => new FieldSelectionMapParser("f(a: \"x\u0000y\")").Parse();

        // assert
        Assert.Equal(
            "Invalid character within string: '\u0000'.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_ControlCharacterInBlockString_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act() => new FieldSelectionMapParser("f(a: \"\"\"x\u0000y\"\"\")").Parse();

        // assert
        Assert.Equal(
            "Invalid character within string: '\u0000'.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_TrailingCommaInArguments_IsAllowed()
    {
        // arrange & act
        // commas are treated as insignificant whitespace by the lexer.
        var result = new FieldSelectionMapParser("f(a: 1,)").Parse().Print(indented: false);

        // assert
        Assert.Equal("f(a: 1)", result);
    }

    [Fact]
    public void Parse_WithNodeLimitExceeded_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act()
        {
            var parser = new FieldSelectionMapParser(
                "field1.field2",
                new FieldSelectionMapParserOptions(maxAllowedNodes: 2));

            parser.Parse();
        }

        // assert
        Assert.Equal(
            "Source text contains more than 2 nodes. Parsing aborted.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_PathSegmentFollowedByIntValue_ThrowsSyntaxException()
    {
        // arrange & act
        static void Act() => new FieldSelectionMapParser("a.1").Parse();

        // assert
        Assert.Equal(
            "Expected a 'Name'-token, but found a 'IntValue'-token.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_ArgumentValueNodesCountAgainstNodeLimit_ThrowsSyntaxException()
    {
        // arrange & act
        // "f(a: [1])" needs nine nodes; the extra nesting in "f(a: [[[1]]])" adds two list
        // value nodes, so a budget of ten is only exceeded by the nested argument value.
        static void Act()
        {
            var parser = new FieldSelectionMapParser(
                "f(a: [[[1]]])",
                new FieldSelectionMapParserOptions(maxAllowedNodes: 10));

            parser.Parse();
        }

        // assert
        Assert.Equal(
            "Source text contains more than 10 nodes. Parsing aborted.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("ids->first()", "ids->first()")]
    [InlineData("tags->joinNotNull(\",\")", "tags->joinNotNull(\",\")")]
    [InlineData("price->mul(100)->toString()", "price->mul(100)->toString()")]
    [InlineData("items->first().{ id }", "items->first().{ id }")]
    [InlineData("{ userId: ids->first() }", "{ userId: ids->first() }")]
    [InlineData("addresses->first().city", "addresses->first().city")]
    [InlineData("addresses->first().city->upper()", "addresses->first().city->upper()")]
    [InlineData("addresses->first().location.lat", "addresses->first().location.lat")]
    [InlineData("matrix->first()[id]", "matrix->first()[id]")]
    [InlineData("a.b.c->f()", "a.b.c->f()")]
    [InlineData("$ctx.value->f()", "$ctx.value->f()")]
    [InlineData("a->f() | b->g()", "a->f() | b->g()")]
    [InlineData("a->f(1, 1.5, \"s\", true, null, ENUM, [1, 2], { k: 1 })", "a->f(1, 1.5, \"s\", true, null, ENUM, [1, 2], { k: 1 })")]
    [InlineData("a->f(1, 2,)", "a->f(1, 2)")]
    [InlineData("a->f(-1)", "a->f(-1)")]
    [InlineData("a->f($args.x(a: 1, b: 2))", "a->f($args.x(a: 1, b: 2))")]
    [InlineData("a -> f() -> g()", "a->f()->g()")]
    [InlineData("a\n->\nf()", "a->f()")]
    public void Parse_FunctionCall_Valid(string sourceText, string expected)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("ids->first", "Expected a 'LeftParenthesis'-token, but found a 'EndOfFile'-token.")]
    [InlineData("ids->", "Expected a 'Name'-token, but found a 'EndOfFile'-token.")]
    [InlineData("ids->()", "Expected a 'Name'-token, but found a 'LeftParenthesis'-token.")]
    [InlineData("ids->1()", "Expected a 'Name'-token, but found a 'IntValue'-token.")]
    [InlineData("ids->first(", "Unexpected token: 'EndOfFile'.")]
    [InlineData("ids->first(a: 1)", "Expected ',' between function arguments.")]
    [InlineData("ids->first(a.b)", "Expected ',' between function arguments.")]
    [InlineData("ids->first(1 2)", "Expected ',' between function arguments.")]
    [InlineData("ids->first(1", "Expected a 'RightParenthesis'-token, but found a 'EndOfFile'-token.")]
    [InlineData("ids->first(1,", "Unexpected token: 'EndOfFile'.")]
    [InlineData("ids->first().", "Expected a 'Name'-token, but found a 'EndOfFile'-token.")]
    [InlineData("ids->first()->", "Expected a 'Name'-token, but found a 'EndOfFile'-token.")]
    [InlineData("ids- >first()", "Invalid number, expected a digit but got ' '.")]
    [InlineData("->first()", "Unexpected token: 'Arrow'.")]
    [InlineData("{ ids->first() }", "Expected a 'Name'-token, but found a 'Arrow'-token.")]
    [InlineData("a->f($args.x, (a: 1))", "Unexpected token: 'LeftParenthesis'.")]
    [InlineData("a->f($args.x, <T>.y)", "Unexpected token: 'LeftAngleBracket'.")]
    [InlineData("a->f($args, .x)", "Expected a 'Period'-token, but found a 'Comma'-token.")]
    [InlineData("a->f($args.x<T>, .y)", "Expected a 'Period'-token, but found a 'Comma'-token.")]
    [InlineData("a->f($args.x., y)", "Expected a 'Name'-token, but found a 'Comma'-token.")]
    [InlineData("a->f($args.x->, g())", "Expected a 'Name'-token, but found a 'Comma'-token.")]
    [InlineData("a->f($args.x->g, ())", "Expected a 'LeftParenthesis'-token, but found a 'Comma'-token.")]
    [InlineData("a->f($, (1))", "Expected a 'Name'-token, but found a 'Comma'-token.")]
    [InlineData("a->f($, args.x)", "Expected a 'Name'-token, but found a 'Comma'-token.")]
    [InlineData("a->f($args.x<, T>.y)", "Expected a 'Name'-token, but found a 'Comma'-token.")]
    [InlineData("a->f($args.x<T,>.y)", "Expected a 'RightAngleBracket'-token, but found a 'Comma'-token.")]
    public void Parse_FunctionCall_Invalid(string sourceText, string expectedMessage)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            expectedMessage,
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_FunctionCallChain_ProducesLastCallAsOuterNode()
    {
        // arrange
        var parser = new FieldSelectionMapParser("price->mul(100)->toString()");

        // act
        var outer = Assert.IsType<FunctionCallNode>(parser.Parse());

        // assert
        Assert.Equal("toString", outer.Name.Value);
        Assert.Empty(outer.Arguments);
        Assert.IsType<FunctionCallNode>(outer.Receiver);
    }

    [Fact]
    public void Parse_FunctionCallChain_ProducesFirstCallAsInnerNode()
    {
        // arrange
        var parser = new FieldSelectionMapParser("price->mul(100)->toString()");

        // act
        var outer = Assert.IsType<FunctionCallNode>(parser.Parse());

        // assert
        var inner = Assert.IsType<FunctionCallNode>(outer.Receiver);
        Assert.Equal("mul", inner.Name.Value);
        Assert.Equal("100", Assert.IsType<IntValueNode>(Assert.Single(inner.Arguments)).Value);
        Assert.IsType<PathNode>(inner.Receiver);
    }

    [Fact]
    public void Parse_FunctionCallFollowedByPathSegment_ProducesFunctionCallPath()
    {
        // arrange
        var parser = new FieldSelectionMapParser("addresses->first().city");

        // act
        var node = Assert.IsType<FunctionCallPathNode>(parser.Parse());

        // assert
        Assert.Equal("city", node.PathSegment.FieldName.Value);
        Assert.Equal("first", Assert.IsType<FunctionCallNode>(node.Receiver).Name.Value);
    }

    [Fact]
    public void Parse_FunctionCallFollowedByObjectSelection_ProducesFunctionCallObjectValueSelection()
    {
        // arrange
        var parser = new FieldSelectionMapParser("items->first().{ id }");

        // act
        var node = Assert.IsType<FunctionCallObjectValueSelectionNode>(parser.Parse());

        // assert
        Assert.Equal("id", Assert.Single(node.ObjectValueSelection.Fields).Name.Value);
        Assert.IsType<FunctionCallNode>(node.Receiver);
    }

    [Fact]
    public void Parse_FunctionCallFollowedByListSelection_ProducesFunctionCallListValueSelection()
    {
        // arrange
        var parser = new FieldSelectionMapParser("matrix->first()[id]");

        // act
        var node = Assert.IsType<FunctionCallListValueSelectionNode>(parser.Parse());

        // assert
        Assert.Equal("[id]", node.ListValueSelection.ToString());
        Assert.IsType<FunctionCallNode>(node.Receiver);
    }

    [Fact]
    public void Parse_FunctionCall_MatchesSnapshot()
    {
        // arrange
        var parser = new FieldSelectionMapParser("items->first(1, \"s\").city");

        // act
        var node = parser.Parse();

        // assert
        node.MatchSnapshot();
    }

    [Theory]
    [InlineData("$(\"order\")", "$(\"order\")")]
    [InlineData("{ kind: $(\"order\") id }", "{ kind: $(\"order\"), id }")]
    [InlineData("{ __typename: $(\"DigitalOrder\") }", "{ __typename: $(\"DigitalOrder\") }")]
    [InlineData("$(\"a,b\")->split(\",\")", "$(\"a,b\")->split(\",\")")]
    [InlineData("$(1)", "$(1)")]
    [InlineData("$(-1.5)", "$(-1.5)")]
    [InlineData("$(true)", "$(true)")]
    [InlineData("$(null)", "$(null)")]
    [InlineData("$(ENUM)", "$(ENUM)")]
    [InlineData("$([1, 2])", "$([1, 2])")]
    [InlineData("$({ k: 1 })", "$({ k: 1 })")]
    [InlineData("$ (\"x\")", "$(\"x\")")]
    [InlineData("$(\"x\")->upper()->lower()", "$(\"x\")->upper()->lower()")]
    [InlineData("$(\"x\").a", "$(\"x\").a")]
    [InlineData("$(\"x\").{ a }", "$(\"x\").{ a }")]
    [InlineData("$(\"x\")[a]", "$(\"x\")[a]")]
    [InlineData("$(\"x\") | a", "$(\"x\") | a")]
    [InlineData("a | $(\"x\")", "a | $(\"x\")")]
    [InlineData("$ctx.value", "$ctx.value")]
    [InlineData("$args.id", "$args.id")]
    public void Parse_FixedValue_Valid(string sourceText, string expected)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("$()", "Unexpected token: 'RightParenthesis'.")]
    [InlineData("$(1, 2)", "Expected a 'RightParenthesis'-token, but found a 'IntValue'-token.")]
    [InlineData("$(", "Unexpected token: 'EndOfFile'.")]
    [InlineData("$(\"x\"", "Expected a 'RightParenthesis'-token, but found a 'EndOfFile'-token.")]
    [InlineData("$(a.b)", "Expected a 'RightParenthesis'-token, but found a 'Period'-token.")]
    [InlineData("$(a->f())", "Expected a 'RightParenthesis'-token, but found a 'Arrow'-token.")]
    [InlineData("$($(1))", "Unexpected token: 'Dollar'.")]
    [InlineData("$", "Expected a 'Name'-token, but found a 'EndOfFile'-token.")]
    [InlineData("$(\"x\")->", "Expected a 'Name'-token, but found a 'EndOfFile'-token.")]
    public void Parse_FixedValue_Invalid(string sourceText, string expectedMessage)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            expectedMessage,
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_FixedValue_ProducesLiteralValueSelection()
    {
        // arrange
        var parser = new FieldSelectionMapParser("$(\"order\")");

        // act
        var node = Assert.IsType<LiteralValueSelectionNode>(parser.Parse());

        // assert
        Assert.Equal("order", Assert.IsType<StringValueNode>(node.Value).Value);
    }

    [Fact]
    public void Parse_FixedValueCallChain_UsesLiteralAsReceiver()
    {
        // arrange
        var parser = new FieldSelectionMapParser("$(\"a,b\")->split(\",\")");

        // act
        var call = Assert.IsType<FunctionCallNode>(parser.Parse());

        // assert
        Assert.Equal("split", call.Name.Value);
        Assert.Equal("a,b", Assert.IsType<StringValueNode>(
            Assert.IsType<LiteralValueSelectionNode>(call.Receiver).Value).Value);
    }

    [Fact]
    public void Parse_FixedValueAsObjectField_ProducesLiteralValueSelection()
    {
        // arrange
        var parser = new FieldSelectionMapParser("{ kind: $(\"order\") id }");

        // act
        var node = Assert.IsType<ObjectValueSelectionNode>(parser.Parse());

        // assert
        Assert.Equal(2, node.Fields.Length);
        Assert.IsType<LiteralValueSelectionNode>(node.Fields[0].ValueSelection);
        Assert.Null(node.Fields[1].ValueSelection);
    }

    [Fact]
    public void Parse_FixedValueNodesCountAgainstNodeLimit_ThrowsSyntaxException()
    {
        // arrange & act
        // "$(1)" needs four nodes, so a budget of three is exceeded
        static void Act()
        {
            var parser = new FieldSelectionMapParser(
                "$(1)",
                new FieldSelectionMapParserOptions(maxAllowedNodes: 3));

            parser.Parse();
        }

        // assert
        Assert.Equal(
            "Source text contains more than 3 nodes. Parsing aborted.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_FixedValueWithinNodeLimit_Succeeds()
    {
        // arrange
        var parser = new FieldSelectionMapParser(
            "$(1)",
            new FieldSelectionMapParserOptions(maxAllowedNodes: 4));

        // act
        var node = parser.Parse();

        // assert
        Assert.IsType<LiteralValueSelectionNode>(node);
    }

    [Theory]
    [InlineData(
        "items->filter(i => i.status->eq(\"ACTIVE\"))",
        "items->filter(i => i.status->eq(\"ACTIVE\"))")]
    [InlineData("total->gt($args.limit)", "total->gt($args.limit)")]
    [InlineData(
        "orders->filter(o => o.lines->find(l => l.sku->eq(o.primarySku)))",
        "orders->filter(o => o.lines->find(l => l.sku->eq(o.primarySku)))")]
    [InlineData("items->filter(i => i.a->eq(i))", "items->filter(i => i.a->eq(i))")]
    [InlineData("a->f(x => x)", "a->f(x => x)")]
    [InlineData("a->f(x=>x.b)", "a->f(x => x.b)")]
    [InlineData("a->f(x\n=>\nx.b)", "a->f(x => x.b)")]
    [InlineData("a->f(x => $args.limit)", "a->f(x => $args.limit)")]
    [InlineData("a->f(x => $(1))", "a->f(x => $(1))")]
    [InlineData("a->f(x => x.{ id })", "a->f(x => x.{ id })")]
    [InlineData("a->f(x => x.b->g(y => y.c->eq(x.d)))", "a->f(x => x.b->g(y => y.c->eq(x.d)))")]
    [InlineData("a->f(x => x.b, x => x.c)", "a->f(x => x.b, x => x.c)")]
    [InlineData("a->f(x => x.b->eq(X))", "a->f(x => x.b->eq(X))")]
    [InlineData("a->f(x => x->eq(x))", "a->f(x => x->eq(x))")]
    [InlineData("a->f({ k: x => x.b })", "a->f({ k: x => x.b })")]
    [InlineData("a->f([x => x.b, 1])", "a->f([x => x.b, 1])")]
    [InlineData("{ ids: items->map(i => i.id) }", "{ ids: items->map(i => i.id) }")]
    public void Parse_Lambda_Valid(string sourceText, string expected)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(
        "a->f(x => x.b->g(x => x.c))",
        "The lambda parameter 'x' is already defined by an enclosing lambda.")]
    [InlineData(
        "a->f(x => y.b)",
        "A lambda body must start with a lambda parameter or '$'.")]
    [InlineData(
        "a->f(x => { b })",
        "A lambda body must start with a lambda parameter or '$'.")]
    [InlineData(
        "a->f(x => <T>.b)",
        "A lambda body must start with a lambda parameter or '$'.")]
    [InlineData("a->f(x =>)", "Unexpected token: 'RightParenthesis'.")]
    [InlineData("a->f(x =>", "Unexpected token: 'EndOfFile'.")]
    [InlineData("a->f(x => 1)", "Unexpected token: 'IntValue'.")]
    [InlineData("a->f((x) => x)", "Unexpected token: 'LeftParenthesis'.")]
    [InlineData("a->f(=> x)", "Unexpected token: 'FatArrow'.")]
    [InlineData("a->f(x, => x)", "Unexpected token: 'FatArrow'.")]
    [InlineData("a->f([x, => x])", "Unexpected token: 'FatArrow'.")]
    [InlineData("a->f(x =>, x)", "Unexpected token: 'Comma'.")]
    [InlineData("a->f(x => $args, .y)", "Expected a 'Period'-token, but found a 'Comma'-token.")]
    [InlineData("a->f(x = x)", "Unexpected character '='.")]
    [InlineData("a->f(x => x.b)->g(x.c)", "Expected ',' between function arguments.")]
    [InlineData("a->f(x => x.b x => x.c)", "Expected ',' between function arguments.")]
    [InlineData("x => x", "Expected a 'EndOfFile'-token, but found a 'FatArrow'-token.")]
    [InlineData("{ k: x => x }", "Expected a 'Name'-token, but found a 'FatArrow'-token.")]
    public void Parse_Lambda_Invalid(string sourceText, string expectedMessage)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            expectedMessage,
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("total->gt($args.limit)", "total->gt($args.limit)")]
    [InlineData("a->f($ctx.x.y)", "a->f($ctx.x.y)")]
    [InlineData("a->f($args.x->upper())", "a->f($args.x->upper())")]
    [InlineData("a->f($(1))", "a->f($(1))")]
    [InlineData("a->f($(\"x\")->upper())", "a->f($(\"x\")->upper())")]
    [InlineData("a->f($args.x, 1, $ctx.y)", "a->f($args.x, 1, $ctx.y)")]
    [InlineData("status->eq(ACTIVE)", "status->eq(ACTIVE)")]
    [InlineData("a->f(x)", "a->f(x)")]
    [InlineData("a->f({ a: $args.x })", "a->f({ a: $args.x })")]
    [InlineData("a->f({ a: $args.x, b: 1 })", "a->f({ a: $args.x, b: 1 })")]
    [InlineData("a->f({ a: { b: $args.x } })", "a->f({ a: { b: $args.x } })")]
    [InlineData("a->f([$args.x, 1])", "a->f([$args.x, 1])")]
    [InlineData("a->f([[$args.x], [1]])", "a->f([[$args.x], [1]])")]
    [InlineData("a->f({ a: 1 }, [1, ENUM])", "a->f({ a: 1 }, [1, ENUM])")]
    [InlineData("a->f($args.x, [b])", "a->f($args.x, [b])")]
    [InlineData("a->f($args.x,)", "a->f($args.x)")]
    [InlineData("a->f($args.x->g(1), [b])", "a->f($args.x->g(1), [b])")]
    [InlineData("a->f(x => x.b, [c])", "a->f(x => x.b, [c])")]
    [InlineData("a->f($args.x[b])", "a->f($args.x[b])")]
    [InlineData("a->f($args.x, y => y.z)", "a->f($args.x, y => y.z)")]
    [InlineData("a->f(x => x.b(c: 1, d: 2))", "a->f(x => x.b(c: 1, d: 2))")]
    [InlineData("a->f(x => x.{ b, c })", "a->f(x => x.{ b, c })")]
    [InlineData("a->f($([1, 2]), 3)", "a->f($([1, 2]), 3)")]
    public void Parse_ExpressionArgument_Valid(string sourceText, string expected)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public void Parse_Should_ProduceLambdaArgument_When_ArgumentIsLambda()
    {
        // arrange
        var parser = new FieldSelectionMapParser("items->filter(i => i.a->eq(i))");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        var lambda = Assert.IsType<LambdaNode>(Assert.Single(call.Arguments));
        Assert.Equal("i", lambda.Parameter.Value);
        Assert.IsType<FunctionCallNode>(lambda.Body);
    }

    [Fact]
    public void Parse_Should_ProducePathNode_When_ArgumentIsLambdaParameter()
    {
        // arrange
        var parser = new FieldSelectionMapParser("items->filter(i => i.a->eq(i))");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        var lambda = Assert.IsType<LambdaNode>(call.Arguments[0]);
        var body = Assert.IsType<FunctionCallNode>(lambda.Body);
        var argument = Assert.IsType<PathNode>(body.Arguments[0]);
        Assert.Equal("i", argument.ToString());
    }

    [Fact]
    public void Parse_Should_ProduceEnumValue_When_NameIsNotLambdaParameter()
    {
        // arrange
        var parser = new FieldSelectionMapParser("status->eq(ACTIVE)");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        Assert.Equal("ACTIVE", Assert.IsType<EnumValueNode>(Assert.Single(call.Arguments)).Value);
    }

    [Fact]
    public void Parse_Should_ProduceEnumValue_When_NameFollowsLambdaArgument()
    {
        // arrange
        var parser = new FieldSelectionMapParser("a->f(x => x.b, x)");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        Assert.Equal(2, call.Arguments.Length);
        Assert.Equal("x", Assert.IsType<EnumValueNode>(call.Arguments[1]).Value);
    }

    [Fact]
    public void Parse_Should_ProducePathNode_When_ParameterIsNamedLikeEnumValue()
    {
        // arrange
        var parser = new FieldSelectionMapParser("a->f(ACTIVE => ACTIVE.b->eq(ACTIVE))");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        var lambda = Assert.IsType<LambdaNode>(call.Arguments[0]);
        var body = Assert.IsType<FunctionCallNode>(lambda.Body);
        Assert.IsType<PathNode>(body.Arguments[0]);
    }

    [Fact]
    public void Parse_Should_ProducePathNodeWithContextName_When_ArgumentIsContextReference()
    {
        // arrange
        var parser = new FieldSelectionMapParser("total->gt($args.limit)");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        var argument = Assert.IsType<PathNode>(Assert.Single(call.Arguments));
        Assert.Equal("args", argument.ContextName?.Value);
        Assert.Equal("limit", argument.PathSegment.FieldName.Value);
    }

    [Fact]
    public void Parse_Should_ProduceListValueNode_When_ListArgumentHasOnlyConstants()
    {
        // arrange
        var parser = new FieldSelectionMapParser("a->f([1, ENUM])");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        Assert.Equal(2, Assert.IsType<ListValueNode>(Assert.Single(call.Arguments)).Items.Length);
    }

    [Fact]
    public void Parse_Should_ProduceTwoArguments_When_CommaPrecedesListArgument()
    {
        // arrange
        var parser = new FieldSelectionMapParser("a->f($args.x, [b])");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        Assert.Equal(2, call.Arguments.Length);
        Assert.IsType<PathNode>(call.Arguments[0]);
        Assert.IsType<ListValueNode>(call.Arguments[1]);
    }

    [Fact]
    public void Parse_Should_ProduceLiteralListArgument_When_CommaPrecedesLiteralList()
    {
        // arrange
        var parser = new FieldSelectionMapParser("a->f($args.x, [1, 2])");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        Assert.Equal(2, call.Arguments.Length);
        Assert.IsType<PathNode>(call.Arguments[0]);
        Assert.Equal(2, Assert.IsType<ListValueNode>(call.Arguments[1]).Items.Length);
    }

    [Fact]
    public void Parse_Should_ProduceListSelection_When_NoCommaPrecedesBracket()
    {
        // arrange
        var parser = new FieldSelectionMapParser("a->f($args.x[b])");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        Assert.IsType<PathListValueSelectionNode>(Assert.Single(call.Arguments));
    }

    [Fact]
    public void Parse_Should_ThrowSyntaxException_When_FunctionArgumentsAreNotSeparatedByComma()
    {
        // arrange & act
        static void Act() => new FieldSelectionMapParser("a->f(1 2)").Parse();

        // assert
        Assert.Equal(
            "Expected ',' between function arguments.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_Should_ProduceTwoListItems_When_CommaPrecedesBracketInsideListArgument()
    {
        // arrange
        var parser = new FieldSelectionMapParser("a->f([$args.x, [b]])");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        var list = Assert.IsType<FunctionArgumentListNode>(Assert.Single(call.Arguments));
        Assert.Equal(
            [typeof(PathNode), typeof(ListValueNode)],
            list.Items.Select(item => item.GetType()));
    }

    [Fact]
    public void Parse_Should_ProduceTwoArguments_When_CommaPrecedesBracketAfterNestedCall()
    {
        // arrange
        var parser = new FieldSelectionMapParser("a->f($args.x->g(1), [b])");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        Assert.Equal(2, call.Arguments.Length);
        Assert.IsType<FunctionCallNode>(call.Arguments[0]);
        Assert.IsType<ListValueNode>(call.Arguments[1]);
    }

    [Fact]
    public void Parse_Should_ProduceFunctionArgumentListNode_When_ListArgumentHasExpression()
    {
        // arrange
        var parser = new FieldSelectionMapParser("a->f([$args.x, 1])");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        var list = Assert.IsType<FunctionArgumentListNode>(Assert.Single(call.Arguments));
        Assert.IsType<PathNode>(list.Items[0]);
        Assert.IsType<IntValueNode>(list.Items[1]);
    }

    [Fact]
    public void Parse_Should_ProduceObjectValueNode_When_ObjectArgumentHasOnlyConstants()
    {
        // arrange
        var parser = new FieldSelectionMapParser("a->f({ a: 1, b: ENUM })");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        Assert.Equal(2, Assert.IsType<ObjectValueNode>(Assert.Single(call.Arguments)).Fields.Length);
    }

    [Fact]
    public void Parse_Should_ProduceFunctionArgumentObjectNode_When_ObjectArgumentHasExpression()
    {
        // arrange
        var parser = new FieldSelectionMapParser("a->f({ a: $args.x, b: 1 })");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        var obj = Assert.IsType<FunctionArgumentObjectNode>(call.Arguments[0]);
        Assert.Equal("a", obj.Fields[0].Name.Value);
        Assert.IsType<PathNode>(obj.Fields[0].Value);
        Assert.IsType<IntValueNode>(obj.Fields[1].Value);
    }

    [Fact]
    public void Parse_Should_ProduceTwoArguments_When_CommaPrecedesLambda()
    {
        // arrange
        var parser = new FieldSelectionMapParser("a->f($args.x, y => y.z)");

        // act
        var result = parser.Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        Assert.Equal(2, call.Arguments.Length);
        Assert.IsType<PathNode>(call.Arguments[0]);
        Assert.IsType<LambdaNode>(call.Arguments[1]);
    }

    [Theory]
    [InlineData("a->f(x, (a: 1))", "Unexpected token: 'LeftParenthesis'.")]
    [InlineData("a->f(x => x.b, (a: 1))", "Unexpected token: 'LeftParenthesis'.")]
    [InlineData("a->f(x => x.b, <T>.c)", "Unexpected token: 'LeftAngleBracket'.")]
    [InlineData("a->f($args.x., {a})", "Expected a 'Name'-token, but found a 'Comma'-token.")]
    [InlineData("a->f($args.x, .{ b })", "Unexpected token: 'Period'.")]
    [InlineData("a->f($args.x, ->g())", "Unexpected token: 'Arrow'.")]
    [InlineData("a->f($args.x->g(), .b)", "Unexpected token: 'Period'.")]
    [InlineData("a->f($(1), .b)", "Unexpected token: 'Period'.")]
    public void Parse_Should_ThrowSyntaxException_When_CommaPrecedesArgumentContinuation(
        string sourceText,
        string expectedMessage)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            expectedMessage,
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("a->f(, 1)")]
    [InlineData("a->f(1,,2)")]
    [InlineData("a->f(,)")]
    [InlineData("a->f(1,,)")]
    public void Parse_Should_ThrowSyntaxException_When_FunctionArgumentIsEmpty(string sourceText)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            "Unexpected token: 'Comma'.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("a->f(1 2)")]
    [InlineData("a->f($args.x $args.y)")]
    [InlineData("a->f(x => x.b y => y.c)")]
    [InlineData("a->f([1] [2])")]
    public void Parse_Should_ThrowExpectedComma_When_FunctionArgumentsAreNotSeparated(string sourceText)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            "Expected ',' between function arguments.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("a->f()->f()->f()", 11)]
    [InlineData("a->f().b", 10)]
    [InlineData("a->f().{ b }", 11)]
    [InlineData("a->f()[b]", 14)]
    [InlineData("a->f(x => x)", 13)]
    [InlineData("a->f([$args.x, 1])", 14)]
    [InlineData("a->f({ k: $args.x })", 15)]
    public void Parse_Should_Succeed_When_FunctionCallNodesAreWithinNodeLimit(string sourceText, int nodeCount)
    {
        // arrange
        var parser = new FieldSelectionMapParser(
            sourceText,
            new FieldSelectionMapParserOptions(maxAllowedNodes: nodeCount));

        // act
        var node = parser.Parse();

        // assert
        Assert.Equal(sourceText, node.Print(indented: false));
    }

    [Theory]
    [InlineData("a->f()->f()->f()", 11)]
    [InlineData("a->f().b", 10)]
    [InlineData("a->f().{ b }", 11)]
    [InlineData("a->f()[b]", 14)]
    [InlineData("a->f(x => x)", 13)]
    [InlineData("a->f([$args.x, 1])", 14)]
    [InlineData("a->f({ k: $args.x })", 15)]
    public void Parse_Should_ThrowSyntaxException_When_FunctionCallNodesExceedNodeLimit(
        string sourceText,
        int nodeCount)
    {
        // arrange & act
        void Act()
        {
            var parser = new FieldSelectionMapParser(
                sourceText,
                new FieldSelectionMapParserOptions(maxAllowedNodes: nodeCount - 1));

            parser.Parse();
        }

        // assert
        Assert.Equal(
            $"Source text contains more than {nodeCount - 1} nodes. Parsing aborted.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_Should_ThrowSyntaxException_When_DeeplyChainedFunctionCallsExceedNodeLimit()
    {
        // arrange & act
        // each call is two nodes, 205 in total, so a count that only included the call names fits
        var sourceText = "a" + string.Concat(Enumerable.Repeat("->f()", 100));

        void Act()
        {
            var parser = new FieldSelectionMapParser(
                sourceText,
                new FieldSelectionMapParserOptions(maxAllowedNodes: 150));

            parser.Parse();
        }

        // assert
        Assert.Equal(
            "Source text contains more than 150 nodes. Parsing aborted.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("a ?? b")]
    [InlineData("a ?? b ?? $(\"x\")")]
    [InlineData("{ name: displayName ?? fullName }")]
    [InlineData("a ?? b | c")]
    [InlineData("a | b ?? c")]
    [InlineData("a ?? b | c ?? d")]
    [InlineData("{ name: displayName ?? fullName ?? $(\"unknown\"), id }")]
    [InlineData("a.{ b } ?? c.{ d }")]
    [InlineData("a[b ?? c]")]
    [InlineData("a[b ?? c | d]")]
    [InlineData("$ctx.a ?? <Book>.b")]
    [InlineData("a->f() ?? b")]
    [InlineData("a->f(1, 2) ?? b->g($args.x, $args.y) ?? $(\"x\")")]
    [InlineData("{ a: x->f(1, 2) ?? y, b: z ?? $(1) }")]
    [InlineData("$(\"a,b\") ?? $(\"c\")")]
    public void Parse_Coalesce_Valid(string sourceText)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(sourceText, result);
    }

    [Theory]
    [InlineData("a??b", "a ?? b")]
    [InlineData("a ?? b,, ?? c", "a ?? b ?? c")]
    [InlineData("{ a: b ?? c, d: e }", "{ a: b ?? c, d: e }")]
    [InlineData("a->f(1,)??b", "a->f(1) ?? b")]
    [InlineData("a->f(1 , 2 ,) ?? b", "a->f(1, 2) ?? b")]
    public void Parse_Should_CanonicalizeCoalesce_When_SourceHasExtraWhitespaceOrCommas(string sourceText, string expected)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public void Parse_Should_ProduceFlatCoalesce_When_FallbacksAreChained()
    {
        // arrange & act
        var node = new FieldSelectionMapParser("a ?? b ?? c").Parse();

        // assert
        var coalesce = Assert.IsType<CoalesceValueSelectionNode>(node);
        Assert.Equal(["a", "b", "c"], coalesce.Branches.Select(b => b.ToString()));
    }

    [Fact]
    public void Parse_Should_BindCoalesceTighterThanChoice_When_BothOperatorsAreMixed()
    {
        // arrange & act
        var node = new FieldSelectionMapParser("a ?? b | c | d ?? e").Parse();

        // assert
        var choice = Assert.IsType<ChoiceValueSelectionNode>(node);
        Assert.Equal(["a ?? b", "c", "d ?? e"], choice.Branches.Select(b => b.ToString()));
        Assert.Equal(
            [
                FieldSelectionMapSyntaxKind.CoalesceValueSelection,
                FieldSelectionMapSyntaxKind.Path,
                FieldSelectionMapSyntaxKind.CoalesceValueSelection
            ],
            choice.Branches.Select(b => b.Kind));
    }

    [Fact]
    public void Parse_Should_KeepFunctionCallArgumentsAndCoalesceBranches_When_CallsHaveCommas()
    {
        // arrange & act
        var node = new FieldSelectionMapParser("a->f(1, 2) ?? b->g(3, 4)").Parse();

        // assert
        var coalesce = Assert.IsType<CoalesceValueSelectionNode>(node);
        var first = Assert.IsType<FunctionCallNode>(coalesce.Branches[0]);
        var second = Assert.IsType<FunctionCallNode>(coalesce.Branches[1]);
        Assert.Equal(2, first.Arguments.Length);
        Assert.Equal(2, second.Arguments.Length);
    }

    [Theory]
    [InlineData("a ??", "Unexpected token: 'EndOfFile'.")]
    [InlineData("?? a", "Unexpected token: 'QuestionQuestion'.")]
    [InlineData("a ?? ?? b", "Unexpected token: 'QuestionQuestion'.")]
    [InlineData("a ?? | b", "Unexpected token: 'Pipe'.")]
    [InlineData("a | ?? b", "Unexpected token: 'QuestionQuestion'.")]
    [InlineData("{ a: b ?? }", "Unexpected token: 'RightBrace'.")]
    [InlineData("a[b ??]", "Unexpected token: 'RightSquareBracket'.")]
    [InlineData("a->f() ??", "Unexpected token: 'EndOfFile'.")]
    [InlineData("a ?", "Unexpected character '?'.")]
    [InlineData("a ? ? b", "Unexpected character '?'.")]
    [InlineData("a ??? b", "Unexpected character '?'.")]
    [InlineData("a ?! b", "Unexpected character '?'.")]
    public void Parse_Coalesce_Invalid(string sourceText, string expectedMessage)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            expectedMessage,
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("a->f(1 ?? 2)")]
    [InlineData("a->f(1 | 2)")]
    [InlineData("a->f(\"x\" ?? \"y\")")]
    [InlineData("a->f(ACTIVE ?? $args.x)")]
    [InlineData("a->f([1, 2] ?? $args.x)")]
    public void Parse_Should_ThrowExpectedComma_When_OperatorFollowsLiteralArgument(string sourceText)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            "Expected ',' between function arguments.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("a ?? b", 10)]
    [InlineData("a ?? b ?? c", 14)]
    [InlineData("a->f(1, 2) ?? b", 14)]
    public void Parse_Should_Succeed_When_CoalesceNodesAreWithinNodeLimit(string sourceText, int nodeCount)
    {
        // arrange
        var parser = new FieldSelectionMapParser(
            sourceText,
            new FieldSelectionMapParserOptions(maxAllowedNodes: nodeCount));

        // act
        var node = parser.Parse();

        // assert
        Assert.Equal(sourceText, node.Print(indented: false));
    }

    [Theory]
    [InlineData("a ?? b", 10)]
    [InlineData("a ?? b ?? c", 14)]
    [InlineData("a->f(1, 2) ?? b", 14)]
    public void Parse_Should_ThrowSyntaxException_When_CoalesceNodesExceedNodeLimit(
        string sourceText,
        int nodeCount)
    {
        // arrange & act
        void Act()
        {
            var parser = new FieldSelectionMapParser(
                sourceText,
                new FieldSelectionMapParserOptions(maxAllowedNodes: nodeCount - 1));

            parser.Parse();
        }

        // assert
        Assert.Equal(
            $"Source text contains more than {nodeCount - 1} nodes. Parsing aborted.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_Should_SetCoalesceLocation_When_CoalesceIsParsed()
    {
        // arrange & act
        var node = new FieldSelectionMapParser("{ a: b ?? c }").Parse();

        // assert
        var field = Assert.Single(Assert.IsType<ObjectValueSelectionNode>(node).Fields);
        var coalesce = Assert.IsType<CoalesceValueSelectionNode>(field.ValueSelection);
        Assert.Equal(5, coalesce.Location!.Start);
        Assert.Equal(6, coalesce.Location.Column);
    }

    [Theory]
    [InlineData("$('x')", "x")]
    [InlineData("$('')", "")]
    [InlineData("$(',')", ",")]
    [InlineData("$('it\\'s')", "it's")]
    [InlineData("$('say \"hi\"')", "say \"hi\"")]
    [InlineData("$('say \\\"hi\\\"')", "say \"hi\"")]
    [InlineData("$('a\\nb\\tc\\\\d\\/e')", "a\nb\tc\\d/e")]
    [InlineData("$('\\u0041\\uD83D\\uDE00')", "A😀")]
    [InlineData("$(\"a'b\")", "a'b")]
    public void Parse_SingleQuotedString_Valid(string sourceText, string expectedValue)
    {
        // arrange & act
        var node = new FieldSelectionMapParser(sourceText).Parse();

        // assert
        var literal = Assert.IsType<LiteralValueSelectionNode>(node);
        Assert.Equal(expectedValue, Assert.IsType<StringValueNode>(literal.Value).Value);
    }

    [Fact]
    public void Parse_Should_ProduceStringArgument_When_FunctionArgumentIsSingleQuoted()
    {
        // arrange & act
        var node = new FieldSelectionMapParser("tags->joinNotNull(',')").Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(node);
        Assert.Equal(",", Assert.IsType<StringValueNode>(Assert.Single(call.Arguments)).Value);
    }

    [Fact]
    public void Parse_Should_ProduceStringValue_When_FieldArgumentIsSingleQuoted()
    {
        // arrange & act
        var node = new FieldSelectionMapParser("a(b: 'c')").Parse();

        // assert
        var argument = Assert.Single(Assert.IsType<PathNode>(node).PathSegment.Arguments);
        Assert.Equal("c", Assert.IsType<StringValueNode>(argument.Value).Value);
    }

    [Theory]
    [InlineData("$('a)", "Unterminated string value.")]
    [InlineData("$('a\\')", "Unterminated string value.")]
    [InlineData("$('\\q')", "Invalid character escape sequence: '\\q'.")]
    [InlineData("$(\"it\\'s\")", "Invalid character escape sequence: '\\''.")]
    [InlineData("$('a\\u12')", "Invalid Unicode escape sequence.")]
    public void Parse_SingleQuotedString_Invalid(string sourceText, string expectedMessage)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            expectedMessage,
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_Should_ProduceTwoListItems_When_CommaPrecedesBracketAfterLambdaInListArgument()
    {
        // arrange & act
        var node = new FieldSelectionMapParser("a->f([x => x.b, [c]])").Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(node);
        var list = Assert.IsType<FunctionArgumentListNode>(Assert.Single(call.Arguments));
        Assert.Equal(
            [typeof(LambdaNode), typeof(ListValueNode)],
            list.Items.Select(item => item.GetType()));
        Assert.IsType<PathNode>(((LambdaNode)list.Items[0]).Body);
    }

    [Fact]
    public void Parse_Should_ProduceOneListItem_When_NoCommaPrecedesBracketAfterLambdaInListArgument()
    {
        // arrange & act
        var node = new FieldSelectionMapParser("a->f([x => x.b[c]])").Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(node);
        var list = Assert.IsType<FunctionArgumentListNode>(Assert.Single(call.Arguments));
        Assert.Equal([typeof(LambdaNode)], list.Items.Select(item => item.GetType()));
        Assert.IsType<PathListValueSelectionNode>(((LambdaNode)list.Items[0]).Body);
    }

    [Fact]
    public void Parse_Should_ProduceTwoFields_When_CommaPrecedesBracketInObjectArgument()
    {
        // arrange & act
        var node = new FieldSelectionMapParser("a->f({ a: $args.x, b: [1] })").Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(node);
        var obj = Assert.IsType<FunctionArgumentObjectNode>(Assert.Single(call.Arguments));
        Assert.Equal(
            [typeof(PathNode), typeof(ListValueNode)],
            obj.Fields.Select(field => field.Value.GetType()));
    }

    [Theory]
    [InlineData("a->f([[x => x.b, [c]]])", "a->f([[x => x.b, [c]]])")]
    [InlineData("a->f({ a: [x => x.b, [c]] })", "a->f({ a: [x => x.b, [c]] })")]
    [InlineData("a->f([x => x.b [c]])", "a->f([x => x.b[c]])")]
    [InlineData("a->f([1 2])", "a->f([1, 2])")]
    [InlineData("a->f([1, 2,])", "a->f([1, 2])")]
    [InlineData("a->f({ a: 1 b: 2 })", "a->f({ a: 1, b: 2 })")]
    [InlineData("a->f({ a: 1, b: 2, })", "a->f({ a: 1, b: 2 })")]
    [InlineData("a->f($args.x.{ a: b, c })", "a->f($args.x.{ a: b, c })")]
    [InlineData("a->f($args.x.{ a: b c })", "a->f($args.x.{ a: b, c })")]
    [InlineData("a->f($args.x[b,])", "a->f($args.x[b])")]
    public void Parse_Should_KeepCommasOptionalBetweenElements_When_LiteralsAreNestedInArguments(
        string sourceText,
        string expected)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(
        "a->f($args.x.{ a: b, .c })",
        "Expected a 'Name'-token, but found a 'Period'-token.")]
    [InlineData(
        "a->f($args.x.{ a: $args.y, <T>.b })",
        "Expected a 'Name'-token, but found a 'LeftAngleBracket'-token.")]
    [InlineData("a->f([1,, 2])", "Unexpected token: 'Comma'.")]
    [InlineData("a->f({ a: 1,, b: 2 })", "Expected a 'Name'-token, but found a 'Comma'-token.")]
    [InlineData("a->f([x => x.b, .c])", "Unexpected token: 'Period'.")]
    [InlineData("a->f([x => x., c])", "Expected a 'Name'-token, but found a 'Comma'-token.")]
    [InlineData(
        "a->f({ a: x => x.b, ->g() })",
        "Expected a 'Name'-token, but found a 'Arrow'-token.")]
    public void Parse_Should_ThrowSyntaxException_When_CommaPrecedesContinuationInNestedArgument(
        string sourceText,
        string expectedMessage)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            expectedMessage,
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Fact]
    public void Parse_Should_ContinuePathAcrossComma_When_ObjectSelectionIsOutsideCallArguments()
    {
        // arrange & act
        var result = new FieldSelectionMapParser("{ a: b, .c }").Parse().Print(indented: false);

        // assert
        Assert.Equal("{ a: b.c }", result);
    }

    [Theory]
    [InlineData("a->f($args.x ?? $args.y)")]
    [InlineData("a->f($args.x ?? $args.y ?? $(\"n\"))")]
    [InlineData("a->f($args.x | $args.y)")]
    [InlineData("a->f($args.x ?? $args.y | $args.z ?? $args.w)")]
    [InlineData("a->f($args.x ?? $args.y, 1)")]
    [InlineData("a->f($args.x ?? $args.y, $args.z | $args.w)")]
    [InlineData("a->f($args.x->g(1, 2) ?? $(\"d\"))")]
    [InlineData("items->filter(x => x.a ?? $(\"n\"))")]
    [InlineData("items->filter(x => x.a | x.b)")]
    [InlineData("a->f(x => x.a ?? x.b, y => y.c | $args.d)")]
    [InlineData("a->f(x => x.a ?? x.b->g(y => y.c ?? x.d))")]
    [InlineData("a->f([$args.x ?? $args.y, 1])")]
    [InlineData("a->f({ k: $args.x ?? $args.y, l: 1 })")]
    [InlineData("a->f($args.x.{ b: c ?? d, e })")]
    [InlineData("a->f(x => x.{ b: c ?? d | e })")]
    [InlineData("a->f($args.x ?? $args.y) ?? b")]
    public void Parse_Should_AcceptOperators_When_ArgumentIsValueSelection(string sourceText)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(sourceText, result);
    }

    [Fact]
    public void Parse_Should_ProduceCoalesceArgument_When_ArgumentUsesCoalesce()
    {
        // arrange & act
        var node = new FieldSelectionMapParser("a->f($args.x ?? $args.y, 1)").Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(node);
        Assert.Equal(2, call.Arguments.Length);
        var coalesce = Assert.IsType<CoalesceValueSelectionNode>(call.Arguments[0]);
        Assert.Equal(["$args.x", "$args.y"], coalesce.Branches.Select(b => b.ToString()));
        Assert.IsType<IntValueNode>(call.Arguments[1]);
    }

    [Fact]
    public void Parse_Should_ProduceChoiceBody_When_LambdaBodyUsesPipe()
    {
        // arrange & act
        var node = new FieldSelectionMapParser("a->f(x => x.a ?? x.b | x.c, 1)").Parse();

        // assert
        var call = Assert.IsType<FunctionCallNode>(node);
        var lambda = Assert.IsType<LambdaNode>(call.Arguments[0]);
        var choice = Assert.IsType<ChoiceValueSelectionNode>(lambda.Body);
        Assert.Equal(["x.a ?? x.b", "x.c"], choice.Branches.Select(b => b.ToString()));
        Assert.IsType<IntValueNode>(call.Arguments[1]);
    }

    [Theory]
    [InlineData("a->f($args.x ?? 1)", "Unexpected token: 'IntValue'.")]
    [InlineData(
        "a->f($args.x ?? y)",
        "An operand of a function call argument must start with a lambda parameter or '$'.")]
    [InlineData(
        "a->f($args.x | y)",
        "An operand of a function call argument must start with a lambda parameter or '$'.")]
    [InlineData(
        "a->f($args.x ?? { b })",
        "An operand of a function call argument must start with a lambda parameter or '$'.")]
    [InlineData(
        "a->f(x => x.b ?? c)",
        "An operand of a function call argument must start with a lambda parameter or '$'.")]
    [InlineData("a->f(x => x.b ?? [c])", "Unexpected token: 'LeftSquareBracket'.")]
    [InlineData("a->f($args.x ?? \"y\")", "Unexpected token: 'StringValue'.")]
    [InlineData("a->f($args.x ?? $args.y ?? 2)", "Unexpected token: 'IntValue'.")]
    [InlineData("a->f($args.x, ?? $args.y)", "Unexpected token: 'QuestionQuestion'.")]
    [InlineData("a->f($args.x, | $args.y)", "Unexpected token: 'Pipe'.")]
    [InlineData("a->f($args.x ??, $args.y)", "Unexpected token: 'Comma'.")]
    [InlineData("a->f($args.x |, $args.y)", "Unexpected token: 'Comma'.")]
    [InlineData("a->f(x => x.b ??, x)", "Unexpected token: 'Comma'.")]
    [InlineData("a->f($args.x ?? )", "Unexpected token: 'RightParenthesis'.")]
    [InlineData("a->f($args.x ?? $args.y ??)", "Unexpected token: 'RightParenthesis'.")]
    [InlineData("a->f($args.x ?? ?? $args.y)", "Unexpected token: 'QuestionQuestion'.")]
    public void Parse_Should_ThrowSyntaxException_When_ArgumentOperandIsInvalid(
        string sourceText,
        string expectedMessage)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            expectedMessage,
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("a->f($args.x ?? $args.y)", 18)]
    [InlineData("a->f($args.x | $args.y)", 18)]
    [InlineData("a->f(x => x.b ?? x.c)", 22)]
    public void Parse_Should_Succeed_When_ArgumentOperatorNodesAreWithinNodeLimit(
        string sourceText,
        int nodeCount)
    {
        // arrange
        var options = new FieldSelectionMapParserOptions(maxAllowedNodes: nodeCount);

        // act
        var node = new FieldSelectionMapParser(sourceText, options).Parse();

        // assert
        Assert.Equal(sourceText, node.Print(indented: false));
    }

    [Theory]
    [InlineData("a->f($args.x ?? $args.y)", 18)]
    [InlineData("a->f($args.x | $args.y)", 18)]
    [InlineData("a->f(x => x.b ?? x.c)", 22)]
    public void Parse_Should_ThrowSyntaxException_When_ArgumentOperatorNodesExceedNodeLimit(
        string sourceText,
        int nodeCount)
    {
        // arrange & act
        void Act()
        {
            var options = new FieldSelectionMapParserOptions(maxAllowedNodes: nodeCount - 1);
            new FieldSelectionMapParser(sourceText, options).Parse();
        }

        // assert
        Assert.Equal(
            $"Source text contains more than {nodeCount - 1} nodes. Parsing aborted.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("address.'postal-code'", "address.'postal-code'")]
    [InlineData("'@odata.count'", "'@odata.count'")]
    [InlineData("{ soldTo: 'sold-to' }", "{ soldTo: 'sold-to' }")]
    [InlineData("{ 'sold-to': soldTo }", "{ 'sold-to': soldTo }")]
    [InlineData("$response.headers.'x-request-id'->first()", "$response.headers.'x-request-id'->first()")]
    [InlineData("tags->joinNotNull(',')", "tags->joinNotNull(\",\")")]
    [InlineData("address.\"postal-code\"", "address.'postal-code'")]
    [InlineData("{ \"sold-to\": soldTo }", "{ 'sold-to': soldTo }")]
    [InlineData("'a'.b.'c'", "'a'.b.'c'")]
    [InlineData("$args.'x-y'", "$args.'x-y'")]
    [InlineData("a.'b'[c]", "a.'b'[c]")]
    [InlineData("a.'b'.{ c }", "a.'b'.{ c }")]
    [InlineData("a<T>.'b'", "a<T>.'b'")]
    [InlineData("'a'->f()", "'a'->f()")]
    [InlineData("a->f().'b-c'", "a->f().'b-c'")]
    [InlineData("a->f($args.'x-y')", "a->f($args.'x-y')")]
    [InlineData("a->f(x => x.'y-z')", "a->f(x => x.'y-z')")]
    [InlineData("{ 'a-b': 'c-d', e: f }", "{ 'a-b': 'c-d', e: f }")]
    [InlineData("{ a: { 'b-c': d } }", "{ a: { 'b-c': d } }")]
    [InlineData("'a-b' ?? 'c-d' | 'e-f'", "'a-b' ?? 'c-d' | 'e-f'")]
    [InlineData("a.'it\\'s'", "a.'it\\'s'")]
    [InlineData("a.\"it's\"", "a.'it\\'s'")]
    [InlineData("a.'say \"hi\"'", "a.'say \"hi\"'")]
    [InlineData("a.\"say \\\"hi\\\"\"", "a.'say \"hi\"'")]
    [InlineData("a.'back\\\\slash'", "a.'back\\\\slash'")]
    [InlineData("a.'tab\\there'", "a.'tab\\there'")]
    [InlineData("a.'\\u0041-b'", "a.'A-b'")]
    public void Parse_QuotedKey_Valid(string sourceText, string expected)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public void Parse_Should_MarkPathSegmentAsQuoted_When_KeyIsQuoted()
    {
        // arrange & act
        var node = new FieldSelectionMapParser("address.'postal-code'").Parse();

        // assert
        var segment = Assert.IsType<PathNode>(node).PathSegment;
        Assert.False(segment.IsFieldNameQuoted);
        Assert.Equal("address", segment.FieldName.Value);
        Assert.True(segment.PathSegment!.IsFieldNameQuoted);
        Assert.Equal("postal-code", segment.PathSegment.FieldName.Value);
    }

    [Fact]
    public void Parse_Should_MarkObjectFieldAsQuoted_When_MemberNameIsQuoted()
    {
        // arrange & act
        var node = new FieldSelectionMapParser("{ 'sold-to': soldTo, other: x }").Parse();

        // assert
        var fields = Assert.IsType<ObjectValueSelectionNode>(node).Fields;
        Assert.True(fields[0].IsNameQuoted);
        Assert.Equal("sold-to", fields[0].Name.Value);
        Assert.False(fields[1].IsNameQuoted);
        Assert.Equal("other", fields[1].Name.Value);
    }

    [Theory]
    [InlineData("{ 'sold-to' }", "Expected a 'Colon'-token, but found a 'RightBrace'-token.")]
    [InlineData("{ 'a', b }", "Expected a 'Colon'-token, but found a 'Name'-token.")]
    [InlineData(
        "{ 'a'(x: 1): b }",
        "Expected a 'Colon'-token, but found a 'LeftParenthesis'-token.")]
    [InlineData("''", "A quoted key cannot be empty.")]
    [InlineData("a.\"\"", "A quoted key cannot be empty.")]
    [InlineData("{ '': a }", "A quoted key cannot be empty.")]
    [InlineData("'a'(x: 1)", "Expected a 'EndOfFile'-token, but found a 'LeftParenthesis'-token.")]
    [InlineData(
        "a.'b'(x: 1)",
        "Expected a 'EndOfFile'-token, but found a 'LeftParenthesis'-token.")]
    [InlineData("'a'<T>.b", "Expected a 'EndOfFile'-token, but found a 'LeftAngleBracket'-token.")]
    [InlineData("$'a'.b", "Expected a 'Name'-token, but found a 'StringValue'-token.")]
    [InlineData("<'T'>.a", "Expected a 'Name'-token, but found a 'StringValue'-token.")]
    [InlineData("a->'b'()", "Expected a 'Name'-token, but found a 'StringValue'-token.")]
    [InlineData(
        "a.\"\"\"b\"\"\"",
        "Expected a 'Name'-token, but found a 'BlockStringValue'-token.")]
    [InlineData("'a'.", "Expected a 'Name'-token, but found a 'EndOfFile'-token.")]
    [InlineData("a.'b", "Unterminated string value.")]
    [InlineData("a.'b\\q'", "Invalid character escape sequence: '\\q'.")]
    [InlineData("a.\"it\\'s\"", "Invalid character escape sequence: '\\''.")]
    [InlineData("a->f(x => 'a')", "Unexpected token: 'StringValue'.")]
    [InlineData("a->f(x => x.a ?? 'b')", "Unexpected token: 'StringValue'.")]
    [InlineData("a->f($args.x | 'b')", "Unexpected token: 'StringValue'.")]
    public void Parse_QuotedKey_Invalid(string sourceText, string expectedMessage)
    {
        // arrange & act
        void Act() => new FieldSelectionMapParser(sourceText).Parse();

        // assert
        Assert.Equal(
            expectedMessage,
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("'a-b'", 5)]
    [InlineData("a.'b-c'", 7)]
    [InlineData("{ 'a-b': c }", 10)]
    public void Parse_Should_CountQuotedKeys_When_NodeLimitIsSet(string sourceText, int nodeCount)
    {
        // arrange
        var options = new FieldSelectionMapParserOptions(maxAllowedNodes: nodeCount);

        // act
        var node = new FieldSelectionMapParser(sourceText, options).Parse();

        // assert
        Assert.Equal(sourceText, node.Print(indented: false));
    }

    [Theory]
    [InlineData("'a-b'", 5)]
    [InlineData("a.'b-c'", 7)]
    [InlineData("{ 'a-b': c }", 10)]
    public void Parse_Should_ThrowSyntaxException_When_QuotedKeysExceedNodeLimit(
        string sourceText,
        int nodeCount)
    {
        // arrange & act
        void Act()
        {
            var options = new FieldSelectionMapParserOptions(maxAllowedNodes: nodeCount - 1);
            new FieldSelectionMapParser(sourceText, options).Parse();
        }

        // assert
        Assert.Equal(
            $"Source text contains more than {nodeCount - 1} nodes. Parsing aborted.",
            Assert.Throws<FieldSelectionMapSyntaxException>(Act).Message);
    }

    [Theory]
    [InlineData("['a-b']", "['a-b']")]
    [InlineData("[{ 'sold-to': soldTo }]", "[{ 'sold-to': soldTo }]")]
    [InlineData("[\"a-b\"]", "['a-b']")]
    [InlineData("['a-b'] | items['c-d']", "['a-b'] | items['c-d']")]
    [InlineData("items.'a-b'[{ 'c-d': x }]", "items.'a-b'[{ 'c-d': x }]")]
    public void Parse_RootList_QuotedKey_Valid(string sourceText, string expected)
    {
        // arrange & act
        var result = new FieldSelectionMapParser(sourceText).Parse().Print(indented: false);

        // assert
        Assert.Equal(expected, result);
    }
}
