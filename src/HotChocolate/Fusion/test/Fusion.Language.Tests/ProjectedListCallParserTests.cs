namespace HotChocolate.Fusion.Language;

public sealed class ProjectedListCallParserTests
{
    [Fact]
    public void Parse_Should_UseWholeListAsReceiver_When_ArrowFollowsPathProjection()
    {
        // arrange
        const string source = "addresses[zip]->first()";

        // act
        var result = FieldSelectionMapParser.Parse(source);

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        Assert.Equal("first", call.Name.Value);
        var projection = Assert.IsType<PathListValueSelectionNode>(call.Receiver);
        Assert.Equal("addresses", projection.Path.Print(indented: false));
        Assert.Equal("zip", projection.ListValueSelection.ElementSelection.Print(indented: false));
    }

    [Fact]
    public void Parse_Should_UseProjectedListCallAsValue_When_InsideObjectField()
    {
        // arrange
        const string source = "{ zip: addresses[zip]->first() }";

        // act
        var result = FieldSelectionMapParser.Parse(source);

        // assert
        var selection = Assert.IsType<ObjectValueSelectionNode>(result);
        var field = Assert.Single(selection.Fields);
        Assert.Equal("zip", field.Name.Value);
        var call = Assert.IsType<FunctionCallNode>(field.ValueSelection);
        Assert.IsType<PathListValueSelectionNode>(call.Receiver);
    }

    [Fact]
    public void Parse_Should_UseWholeListAsReceiver_When_ArrowFollowsCallProjection()
    {
        // arrange
        const string source = "matrix->first()[id]->last()";

        // act
        var result = FieldSelectionMapParser.Parse(source);

        // assert
        var call = Assert.IsType<FunctionCallNode>(result);
        Assert.Equal("last", call.Name.Value);
        var projection = Assert.IsType<FunctionCallListValueSelectionNode>(call.Receiver);
        Assert.IsType<FunctionCallNode>(projection.Receiver);
        Assert.Equal("id", projection.ListValueSelection.ElementSelection.Print(indented: false));
    }

    [Fact]
    public void Parse_Should_NestCallsInOrder_When_ChainIncludesMultipleProjections()
    {
        // arrange
        const string source = "addresses[zip]->first()->expand()[id]->last()";

        // act
        var result = FieldSelectionMapParser.Parse(source);

        // assert
        var last = Assert.IsType<FunctionCallNode>(result);
        var projection = Assert.IsType<FunctionCallListValueSelectionNode>(last.Receiver);
        var expand = Assert.IsType<FunctionCallNode>(projection.Receiver);
        var first = Assert.IsType<FunctionCallNode>(expand.Receiver);
        Assert.IsType<PathListValueSelectionNode>(first.Receiver);
    }

    [Fact]
    public void Parse_Should_BindCallBeforeCoalesceAndChoice_When_ArrowFollowsProjection()
    {
        // arrange
        const string source = "addresses[zip]->first() ?? fallback | other";

        // act
        var result = FieldSelectionMapParser.Parse(source);

        // assert
        var choice = Assert.IsType<ChoiceValueSelectionNode>(result);
        var coalesce = Assert.IsType<CoalesceValueSelectionNode>(choice.Branches[0]);
        var call = Assert.IsType<FunctionCallNode>(coalesce.Branches[0]);
        Assert.IsType<PathListValueSelectionNode>(call.Receiver);
        Assert.Equal("other", choice.Branches[1].Print(indented: false));
    }

    [Theory]
    [InlineData("addresses[zip]->first()", "addresses[zip]", "addresses[zip]->first()")]
    [InlineData("matrix->first()[id] -> last() ?? fallback", "matrix->first()[id]", "matrix->first()[id] -> last()")]
    public void Parse_Should_PreserveReceiverAndCallRanges_When_ArrowFollowsProjection(
        string source,
        string receiverText,
        string callText)
    {
        // arrange
        var parser = new FieldSelectionMapParser(source);

        // act
        var result = parser.Parse();

        // assert
        var branch = result is CoalesceValueSelectionNode coalesce ? coalesce.Branches[0] : result;
        var call = Assert.IsType<FunctionCallNode>(branch);
        Assert.Equal(new Location(0, receiverText.Length, 1, 1), call.Receiver.Location);
        Assert.Equal(new Location(0, callText.Length, 1, 1), call.Location);
        var list = call.Receiver switch
        {
            PathListValueSelectionNode path => path.ListValueSelection,
            FunctionCallListValueSelectionNode function => function.ListValueSelection,
            _ => throw new InvalidOperationException("Expected a list projection.")
        };
        var listStart = receiverText.IndexOf('[');
        Assert.Equal(new Location(listStart, receiverText.Length, 1, listStart + 1), list.Location);
    }

    [Theory]
    [InlineData("addresses[zip]->first()")]
    [InlineData("{ zip: addresses[zip]->first() }")]
    [InlineData("matrix->first()[id]->last()")]
    [InlineData("addresses[zip]->first()->expand()[id]->last()")]
    [InlineData("addresses[zip]->first() ?? fallback | other")]
    [InlineData("$ctx.addresses[zip]->first(1, 2)")]
    [InlineData("items->pick($args.addresses[zip]->first(), 2)")]
    [InlineData("items->pick($args.matrix->first()[id]->last(), 2)")]
    public void Parse_Should_RoundTrip_When_ArrowFollowsProjection(string source)
    {
        // arrange
        var parser = new FieldSelectionMapParser(source);

        // act
        var printed = parser.Parse().Print(indented: false);
        var reprinted = FieldSelectionMapParser.Parse(printed).Print(indented: false);

        // assert
        Assert.Equal(source, printed);
        Assert.Equal(source, reprinted);
    }

    [Theory]
    [InlineData("addresses[zip]->", "Expected a `Name`-token, but found a `EndOfFile`-token.")]
    [InlineData("matrix->first()[id]->last", "Expected a `LeftParenthesis`-token, but found a `EndOfFile`-token.")]
    [InlineData("addresses[zip]->first(1", "Expected a `RightParenthesis`-token, but found a `EndOfFile`-token.")]
    [InlineData("addresses[zip]->first(1 2)", "Expected ',' between function arguments.")]
    [InlineData("items->pick($args.addresses[zip]->first() 2)", "Expected ',' between function arguments.")]
    [InlineData("items->pick($args.matrix->first()[id]->last() 2)", "Expected ',' between function arguments.")]
    [InlineData("addresses[zip].code", "Expected a `EndOfFile`-token, but found a `Period`-token.")]
    [InlineData("matrix->first()[id][code]", "Expected a `EndOfFile`-token, but found a `LeftSquareBracket`-token.")]
    [InlineData("addresses.{ zip }->first()", "Expected a `EndOfFile`-token, but found a `Arrow`-token.")]
    [InlineData("matrix->first().{ id }->last()", "Expected a `EndOfFile`-token, but found a `Arrow`-token.")]
    [InlineData("$([1, 2])[id]->first()", "Expected a `EndOfFile`-token, but found a `Arrow`-token.")]
    [InlineData("$({ items: [1, 2] }).items[id]->first()", "Expected a `EndOfFile`-token, but found a `Arrow`-token.")]
    public void Parse_Should_RejectMalformedOrUnsupportedContinuation_When_ProjectionIsFollowedByTail(
        string source,
        string expectedMessage)
    {
        // arrange
        Action parse = () => FieldSelectionMapParser.Parse(source);

        // act
        var error = Assert.Throws<FieldSelectionMapSyntaxException>(parse);

        // assert
        Assert.Equal(expectedMessage, error.Message);
    }

    [Fact]
    public void Parse_Should_RejectArrow_When_ReceiverIsBareRootList()
    {
        // arrange
        const string source = "[zip]->first()";

        // act
        var error = Record.Exception(() => FieldSelectionMapParser.Parse(source));

        // assert
        Assert.IsType<FieldSelectionMapSyntaxException>(error);
    }

    [Theory]
    [InlineData("addresses[zip]->first()", 13)]
    [InlineData("matrix->first()[id]->last()", 16)]
    [InlineData("addresses[zip]->first()[id]->last()", 22)]
    public void Parse_Should_EnforceExactNodeLimit_When_ChainIncludesProjection(string source, int nodeCount)
    {
        // arrange
        var exact = new FieldSelectionMapParserOptions(maxAllowedNodes: nodeCount);
        var oneUnder = new FieldSelectionMapParserOptions(maxAllowedNodes: nodeCount - 1);

        // act
        var printed = FieldSelectionMapParser.Parse(source, exact).Print(indented: false);
        var error = Record.Exception(() => FieldSelectionMapParser.Parse(source, oneUnder));

        // assert
        Assert.Equal(source, printed);
        var syntaxError = Assert.IsType<FieldSelectionMapSyntaxException>(error);
        Assert.Equal($"Source text contains more than {nodeCount - 1} nodes. Parsing aborted.", syntaxError.Message);
    }

    [Theory]
    [InlineData("addresses[zip]", typeof(PathListValueSelectionNode))]
    [InlineData("addresses->first()", typeof(FunctionCallNode))]
    [InlineData("matrix->first()[id]", typeof(FunctionCallListValueSelectionNode))]
    public void Parse_Should_KeepExistingShape_When_NoArrowFollowsProjection(string source, Type expectedType)
    {
        // arrange
        var parser = new FieldSelectionMapParser(source);

        // act
        var result = parser.Parse();

        // assert
        Assert.IsType(expectedType, result);
        Assert.Equal(source, result.Print(indented: false));
    }
}
