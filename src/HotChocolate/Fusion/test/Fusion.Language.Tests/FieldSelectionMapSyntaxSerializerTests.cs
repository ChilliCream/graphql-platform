namespace HotChocolate.Fusion.Language;

public sealed class FieldSelectionMapSyntaxSerializerTests
{
    private readonly FieldSelectionMapSyntaxSerializer _serializer
        = new(new SyntaxSerializerOptions { Indented = true });

    private readonly FieldSelectionMapSyntaxSerializer _serializerNoIndent
        = new(new SyntaxSerializerOptions { Indented = false });

    private readonly StringSyntaxWriter _writer
        = new(new StringSyntaxWriterOptions { IndentSize = 4, NewLine = "\n" });

    [Fact]
    public void Serialize_Name_ReturnsExpectedString()
    {
        // arrange
        var nameNode = new NameNode("field1");

        // act
        _serializer.Serialize(nameNode, _writer);

        // assert
        Assert.Equal("field1", _writer.ToString());
    }

    [Fact]
    public void Serialize_PathSegmentSingleFieldName_ReturnsExpectedString()
    {
        // arrange
        var pathSegmentNode = new PathSegmentNode(fieldName: new NameNode("field1"));

        // act
        _serializer.Serialize(pathSegmentNode, _writer);

        // assert
        Assert.Equal("field1", _writer.ToString());
    }

    [Fact]
    public void Serialize_PathSegmentNestedFieldName_ReturnsExpectedString()
    {
        // arrange
        var pathSegmentNode = new PathSegmentNode(
            fieldName: new NameNode("field1"),
            pathSegment: new PathSegmentNode(fieldName: new NameNode("field2")));

        // act
        _serializer.Serialize(pathSegmentNode, _writer);

        // assert
        Assert.Equal("field1.field2", _writer.ToString());
    }

    [Fact]
    public void Serialize_PathSegmentWithTypeName_ReturnsExpectedString()
    {
        // arrange
        var pathSegmentNode = new PathSegmentNode(
            fieldName: new NameNode("field1"),
            typeName: new NameNode("Type1"),
            pathSegment: new PathSegmentNode(fieldName: new NameNode("field2")));

        // act
        _serializer.Serialize(pathSegmentNode, _writer);

        // assert
        Assert.Equal("field1<Type1>.field2", _writer.ToString());
    }

    [Fact]
    public void Serialize_PathSegmentWithTwoTypeNames_ReturnsExpectedString()
    {
        // arrange
        var pathSegmentNode = new PathSegmentNode(
            fieldName: new NameNode("field1"),
            typeName: new NameNode("Type1"),
            pathSegment: new PathSegmentNode(
                fieldName: new NameNode("field2"),
                typeName: new NameNode("Type2"),
                pathSegment: new PathSegmentNode(fieldName: new NameNode("field3"))));

        // act
        _serializer.Serialize(pathSegmentNode, _writer);

        // assert
        Assert.Equal("field1<Type1>.field2<Type2>.field3", _writer.ToString());
    }

    [Fact]
    public void Serialize_PathWithTypeName_ReturnsExpectedString()
    {
        // arrange
        var pathNode = new PathNode(
            pathSegment: new PathSegmentNode(fieldName: new NameNode("field1")),
            typeName: new NameNode("Type1"));

        // act
        _serializer.Serialize(pathNode, _writer);

        // assert
        Assert.Equal("<Type1>.field1", _writer.ToString());
    }

    [Fact]
    public void Serialize_PathWithContextName_ReturnsExpectedString()
    {
        // arrange
        var pathNode = new PathNode(
            contextName: new NameNode("ctx"),
            pathSegment: new PathSegmentNode(fieldName: new NameNode("field1")),
            typeName: null);

        // act
        _serializer.Serialize(pathNode, _writer);

        // assert
        Assert.Equal("$ctx.field1", _writer.ToString());
    }

    [Fact]
    public void Serialize_PathWithContextNameAndTypeName_ReturnsExpectedString()
    {
        // arrange
        var pathNode = new PathNode(
            contextName: new NameNode("ctx"),
            pathSegment: new PathSegmentNode(fieldName: new NameNode("field1")),
            typeName: new NameNode("Type1"));

        // act
        _serializer.Serialize(pathNode, _writer);

        // assert
        Assert.Equal("$ctx<Type1>.field1", _writer.ToString());
    }

    [Fact]
    public void Serialize_SelectedListValue_ReturnsExpectedString()
    {
        // arrange
        var node = new ListValueSelectionNode(
            new PathNode(new PathSegmentNode(new NameNode("field1"))));

        // act
        _serializer.Serialize(node, _writer);

        // assert
        Assert.Equal("[field1]", _writer.ToString());
    }

    [Fact]
    public void Serialize_SelectedObjectField_ReturnsExpectedString()
    {
        // arrange
        var node = new ObjectFieldSelectionNode(
            new NameNode("field1"),
            new PathNode(new PathSegmentNode(new NameNode("field1"))));

        // act
        _serializer.Serialize(node, _writer);

        // assert
        Assert.Equal("field1: field1", _writer.ToString());
    }

    [Fact]
    public void Serialize_SelectedObjectFieldNoSelectedValue_ReturnsExpectedString()
    {
        // arrange
        var selectedObjectFieldNode = new ObjectFieldSelectionNode(
            new NameNode("field1"));

        // act
        _serializer.Serialize(selectedObjectFieldNode, _writer);

        // assert
        Assert.Equal("field1", _writer.ToString());
    }

    [Theory]
    [InlineData(
        """
        {
            field1: field1
        }
        """,
        true)]
    [InlineData("{ field1: field1 }", false)]
    public void Serialize_SelectedObjectValue_ReturnsExpectedString(string result, bool indent)
    {
        // arrange
        var selectedObjectValueNode = new ObjectValueSelectionNode(
            fields:
            [
                new ObjectFieldSelectionNode(
                    new NameNode("field1"),
                    new PathNode(new PathSegmentNode( fieldName: new NameNode("field1"))))
            ]);

        // act
        var serializer = indent ? _serializer : _serializerNoIndent;
        serializer.Serialize(selectedObjectValueNode, _writer);

        // assert
        Assert.Equal(result, _writer.ToString());
    }

    [Theory]
    [InlineData(
        """
        {
            field1
        }
        """,
        true)]
    [InlineData("{ field1 }", false)]
    public void Serialize_SelectedObjectValueNoSelectedValue_ReturnsExpectedString(
        string result,
        bool indent)
    {
        // arrange
        var selectedObjectValueNode = new ObjectValueSelectionNode(
            [new ObjectFieldSelectionNode(new NameNode("field1"))]);

        // act
        var serializer = indent ? _serializer : _serializerNoIndent;
        serializer.Serialize(selectedObjectValueNode, _writer);

        // assert
        Assert.Equal(result, _writer.ToString());
    }

    [Fact]
    public void Serialize_SelectedValueMultiplePaths_ReturnsExpectedString()
    {
        // arrange
        var node = new ChoiceValueSelectionNode(
        [
            new PathNode(
                new PathSegmentNode(
                    new NameNode("field1"),
                    new NameNode("Type1"),
                    new PathSegmentNode(new NameNode("field2")))),
            new PathNode(
                new PathSegmentNode(
                    new NameNode("field1"),
                    new NameNode("Type2"),
                    new PathSegmentNode(new NameNode("field2"))))
        ]);

        // act
        _serializer.Serialize(node, _writer);

        // assert
        Assert.Equal("field1<Type1>.field2 | field1<Type2>.field2", _writer.ToString());
    }

    [Theory]
    [InlineData(
        """
        {
            field1: field1
        } | {
            field2: field2
        }
        """,
        true)]
    [InlineData("{ field1: field1 } | { field2: field2 }", false)]
    public void Serialize_SelectedValueMultipleSelectedObjectValues_ReturnsExpectedString(
        string result,
        bool indent)
    {
        // arrange
        var node = new ChoiceValueSelectionNode(
        [
            new ObjectValueSelectionNode(
            [
                new ObjectFieldSelectionNode(
                    new NameNode("field1"),
                    new PathNode( new PathSegmentNode(new NameNode("field1"))))
            ]),
            new ObjectValueSelectionNode(
            [
                new ObjectFieldSelectionNode(
                    new NameNode("field2"),
                    new PathNode( new PathSegmentNode( new NameNode("field2"))))
            ])
        ]);

        // act
        var serializer = indent ? _serializer : _serializerNoIndent;
        serializer.Serialize(node, _writer);

        // assert
        Assert.Equal(result, _writer.ToString());
    }

    [Theory]
    [InlineData(
        """
        {
            nested: {
                field1: field1
            } | {
                field2: field2
            }
        }
        """,
        true)]
    [InlineData("{ nested: { field1: field1 } | { field2: field2 } }", false)]
    public void Serialize_SelectedValueMultipleSelectedObjectValuesNested_ReturnsExpectedString(
        string result,
        bool indent)
    {
        // arrange
        var selectedValueNode = new ObjectValueSelectionNode(
        [
            new ObjectFieldSelectionNode(
                new NameNode("nested"),
                new ChoiceValueSelectionNode(
                [
                    new ObjectValueSelectionNode(
                    [
                        new ObjectFieldSelectionNode(
                            new NameNode("field1"),
                            new PathNode(new PathSegmentNode(new NameNode("field1"))))
                    ]),
                    new ObjectValueSelectionNode(
                    [
                        new ObjectFieldSelectionNode(
                            new NameNode("field2"),
                            new PathNode(new PathSegmentNode(new NameNode("field2"))))
                    ])
                ]))
        ]);

        // act
        var serializer = indent ? _serializer : _serializerNoIndent;
        serializer.Serialize(selectedValueNode, _writer);

        // assert
        Assert.Equal(result, _writer.ToString());
    }

    [Fact]
    public void Serialize_PathSegmentWithArgument_ReturnsExpectedString()
    {
        // arrange
        var node = new PathSegmentNode(
            location: null,
            fieldName: new NameNode("width"),
            arguments: [new ArgumentNode(new NameNode("unit"), new EnumValueNode("IMPERIAL"))],
            typeName: null,
            pathSegment: null);

        // act
        _serializerNoIndent.Serialize(node, _writer);

        // assert
        Assert.Equal("width(unit: IMPERIAL)", _writer.ToString());
    }

    [Fact]
    public void Serialize_PathSegmentWithMultipleArguments_ReturnsExpectedString()
    {
        // arrange
        var node = new PathSegmentNode(
            location: null,
            fieldName: new NameNode("box"),
            arguments:
            [
                new ArgumentNode(new NameNode("width"), new IntValueNode("1")),
                new ArgumentNode(new NameNode("height"), new IntValueNode("2"))
            ],
            typeName: null,
            pathSegment: null);

        // act
        _serializerNoIndent.Serialize(node, _writer);

        // assert
        Assert.Equal("box(width: 1, height: 2)", _writer.ToString());
    }

    [Theory]
    [InlineData(
        """
        {
            width: width(unit: IMPERIAL)
        }
        """,
        true)]
    [InlineData("{ width: width(unit: IMPERIAL) }", false)]
    public void Serialize_ObjectFieldSelectionWithArgument_ReturnsExpectedString(
        string result,
        bool indent)
    {
        // arrange
        var node = new ObjectValueSelectionNode(
        [
            new ObjectFieldSelectionNode(
                new NameNode("width"),
                new PathNode(
                    new PathSegmentNode(
                        location: null,
                        fieldName: new NameNode("width"),
                        arguments:
                        [
                            new ArgumentNode(new NameNode("unit"), new EnumValueNode("IMPERIAL"))
                        ],
                        typeName: null,
                        pathSegment: null)))
        ]);

        // act
        var serializer = indent ? _serializer : _serializerNoIndent;
        serializer.Serialize(node, _writer);

        // assert
        Assert.Equal(result, _writer.ToString());
    }

    [Fact]
    public void Serialize_ArgumentWithListValue_ReturnsExpectedString()
    {
        // arrange
        var node = new ArgumentNode(
            new NameNode("l"),
            new ListValueNode([new IntValueNode("1"), new IntValueNode("2")]));

        // act
        _serializerNoIndent.Serialize(node, _writer);

        // assert
        Assert.Equal("l: [1, 2]", _writer.ToString());
    }

    [Fact]
    public void Serialize_ArgumentWithObjectValue_ReturnsExpectedString()
    {
        // arrange
        var node = new ArgumentNode(
            new NameNode("o"),
            new ObjectValueNode(
                [
                    new ObjectFieldNode(new NameNode("a"), new IntValueNode("1")),
                    new ObjectFieldNode(
                        new NameNode("b"),
                        new ListValueNode([new IntValueNode("2")]))
                ]));

        // act
        _serializerNoIndent.Serialize(node, _writer);

        // assert
        Assert.Equal("o: { a: 1, b: [2] }", _writer.ToString());
    }

    [Theory]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    public void Serialize_BooleanValue_ReturnsExpectedString(bool value, string result)
    {
        // arrange
        var node = new BooleanValueNode(value);

        // act
        _serializerNoIndent.Serialize(node, _writer);

        // assert
        Assert.Equal(result, _writer.ToString());
    }

    [Fact]
    public void Serialize_NullValue_ReturnsExpectedString()
    {
        // arrange
        var node = new NullValueNode();

        // act
        _serializerNoIndent.Serialize(node, _writer);

        // assert
        Assert.Equal("null", _writer.ToString());
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("6.0221413e23")]
    public void Serialize_FloatValue_ReturnsExpectedString(string value)
    {
        // arrange
        var node = new FloatValueNode(value);

        // act
        _serializerNoIndent.Serialize(node, _writer);

        // assert
        Assert.Equal(value, _writer.ToString());
    }

    [Fact]
    public void Serialize_StringValue_ReturnsExpectedString()
    {
        // arrange
        var node = new StringValueNode("hello");

        // act
        _serializerNoIndent.Serialize(node, _writer);

        // assert
        Assert.Equal("\"hello\"", _writer.ToString());
    }

    [Fact]
    public void Serialize_StringValueWithSpecialCharacters_ReturnsEscapedString()
    {
        // arrange
        var node = new StringValueNode("a\"b\\c\nd\te");

        // act
        _serializerNoIndent.Serialize(node, _writer);

        // assert
        Assert.Equal("\"a\\\"b\\\\c\\nd\\te\"", _writer.ToString());
    }

    [Fact]
    public void Serialize_BlockStringValue_ReturnsTripleQuotedString()
    {
        // arrange
        var node = new StringValueNode(value: "line1\nline2", block: true);

        // act
        _serializerNoIndent.Serialize(node, _writer);

        // assert
        Assert.Equal("\"\"\"\nline1\nline2\n\"\"\"", _writer.ToString());
    }

    [Fact]
    public void Serialize_FunctionCall_ReturnsExpectedString()
    {
        // arrange
        var callNode = new FunctionCallNode(
            new PathNode(new PathSegmentNode(new NameNode("tags"))),
            new NameNode("joinNotNull"),
            [new StringValueNode(",")]);

        // act
        _serializer.Serialize(callNode, _writer);

        // assert
        Assert.Equal("tags->joinNotNull(\",\")", _writer.ToString());
    }

    [Theory]
    [InlineData("ids->first()")]
    [InlineData("price->mul(100)->toString()")]
    [InlineData("addresses->first().city->upper()")]
    [InlineData("items->first().{ id }")]
    [InlineData("matrix->first()[id]")]
    [InlineData("{ userId: ids->first(), tags: tags->joinNotNull(\",\") }")]
    public void Serialize_ParsedFunctionCall_RoundTrips(string sourceText)
    {
        // arrange
        var node = new FieldSelectionMapParser(sourceText).Parse();

        // act
        _serializerNoIndent.Serialize(node, _writer);
        var reparsed = new FieldSelectionMapParser(_writer.ToString()).Parse();

        // assert
        Assert.Equal(sourceText, _writer.ToString());
        Assert.Equal(sourceText, reparsed.Print(indented: false));
    }

    [Fact]
    public void Serialize_Should_ReturnExpectedString_When_NodeIsLambda()
    {
        // arrange
        var lambda = new LambdaNode(
            new NameNode("i"),
            new PathNode(
                new PathSegmentNode(new NameNode("i"), new PathSegmentNode(new NameNode("a")))));

        // act
        _serializer.Serialize(lambda, _writer);

        // assert
        Assert.Equal("i => i.a", _writer.ToString());
    }

    [Fact]
    public void Serialize_Should_ReturnExpectedString_When_NodeIsFunctionArgumentListOrObject()
    {
        // arrange
        var path = new PathNode(
            new NameNode("args"),
            new PathSegmentNode(new NameNode("x")),
            null);
        var node = new FunctionArgumentListNode(
            [
                path,
                new FunctionArgumentObjectNode(
                    [new FunctionArgumentObjectFieldNode(new NameNode("k"), path)])
            ]);

        // act
        _serializerNoIndent.Serialize(node, _writer);

        // assert
        Assert.Equal("[$args.x, { k: $args.x }]", _writer.ToString());
    }

    [Theory]
    [InlineData("items->filter(i => i.status->eq(\"ACTIVE\"))")]
    [InlineData("total->gt($args.limit)")]
    [InlineData("orders->filter(o => o.lines->find(l => l.sku->eq(o.primarySku)))")]
    [InlineData("a->f({ a: $args.x, b: [$args.y, 1] }, [1, ENUM])")]
    public void Serialize_Should_RoundTrip_When_SourceHasLambdaAndExpressionArguments(string sourceText)
    {
        // arrange
        var node = new FieldSelectionMapParser(sourceText).Parse();

        // act
        _serializerNoIndent.Serialize(node, _writer);
        var reparsed = new FieldSelectionMapParser(_writer.ToString()).Parse();

        // assert
        Assert.Equal(sourceText, _writer.ToString());
        Assert.Equal(sourceText, reparsed.Print(indented: false));
    }

    [Fact]
    public void Serialize_LiteralValueSelection_ReturnsExpectedString()
    {
        // arrange
        var node = new LiteralValueSelectionNode(new StringValueNode("order"));

        // act
        _serializer.Serialize(node, _writer);

        // assert
        Assert.Equal("$(\"order\")", _writer.ToString());
    }

    [Theory]
    [InlineData("$(\"order\")")]
    [InlineData("$(1)")]
    [InlineData("$(null)")]
    [InlineData("$(\"a,b\")->split(\",\")")]
    [InlineData("{ kind: $(\"order\"), id }")]
    public void Serialize_ParsedFixedValue_RoundTrips(string sourceText)
    {
        // arrange
        var node = new FieldSelectionMapParser(sourceText).Parse();

        // act
        _serializerNoIndent.Serialize(node, _writer);
        var reparsed = new FieldSelectionMapParser(_writer.ToString()).Parse();

        // assert
        Assert.Equal(sourceText, _writer.ToString());
        Assert.Equal(sourceText, reparsed.Print(indented: false));
    }

    [Theory]
    [InlineData("displayName ?? fullName ?? $(\"unknown\")")]
    [InlineData("a ?? b | c ?? d")]
    [InlineData("{ name: displayName ?? fullName, id }")]
    [InlineData("a->f(1, 2) ?? b->g(x => x.c, $args.y)")]
    public void Serialize_Should_RoundTrip_When_SourceHasCoalesce(string sourceText)
    {
        // arrange
        var node = new FieldSelectionMapParser(sourceText).Parse();

        // act
        _serializerNoIndent.Serialize(node, _writer);
        var reparsed = new FieldSelectionMapParser(_writer.ToString()).Parse();

        // assert
        Assert.Equal(sourceText, _writer.ToString());
        Assert.Equal(sourceText, reparsed.Print(indented: false));
    }

    [Theory]
    [InlineData("sold-to", "'sold-to'")]
    [InlineData("it's", "'it\\'s'")]
    [InlineData("say \"hi\"", "'say \"hi\"'")]
    [InlineData("a\\b", "'a\\\\b'")]
    [InlineData("a\nb\tc", "'a\\nb\\tc'")]
    [InlineData("a\u0001b", "'a\\u0001b'")]
    public void Serialize_Should_WriteSingleQuotedKey_When_PathSegmentIsQuoted(
        string key,
        string expected)
    {
        // arrange
        var node = new PathSegmentNode(
            null,
            new NameNode(key),
            [],
            null,
            null,
            isFieldNameQuoted: true);

        // act
        _serializer.Serialize(node, _writer);

        // assert
        Assert.Equal(expected, _writer.ToString());
    }

    [Fact]
    public void Serialize_Should_WriteQuotedKeyAfterUnquotedKey_When_PathSegmentsAreMixed()
    {
        // arrange
        var node = new PathSegmentNode(
            null,
            new NameNode("a"),
            [],
            null,
            new PathSegmentNode(null, new NameNode("b-c"), [], null, null, isFieldNameQuoted: true));

        // act
        _serializer.Serialize(node, _writer);

        // assert
        Assert.Equal("a.'b-c'", _writer.ToString());
    }

    [Fact]
    public void Serialize_Should_WriteSingleQuotedMemberName_When_ObjectFieldIsQuoted()
    {
        // arrange
        var node = new ObjectValueSelectionNode(
            [
                new ObjectFieldSelectionNode(
                    null,
                    new NameNode("sold-to"),
                    [],
                    new PathNode(new PathSegmentNode(new NameNode("soldTo"))),
                    isNameQuoted: true)
            ]);

        // act
        _serializerNoIndent.Serialize(node, _writer);

        // assert
        Assert.Equal("{ 'sold-to': soldTo }", _writer.ToString());
    }

    [Fact]
    public void Serialize_Should_KeepDoubleQuotedStringValue_When_ValueContainsSingleQuote()
    {
        // arrange
        var node = new StringValueNode("it's \"x\"");

        // act
        _serializer.Serialize(node, _writer);

        // assert
        Assert.Equal("\"it's \\\"x\\\"\"", _writer.ToString());
    }
}
