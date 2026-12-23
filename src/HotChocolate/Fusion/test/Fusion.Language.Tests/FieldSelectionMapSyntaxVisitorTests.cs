namespace HotChocolate.Fusion.Language;

public sealed class FieldSelectionMapSyntaxVisitorTests
{
    [Fact]
    public void Visit_Should_VisitRootListElementsInOrder()
    {
        // arrange
        var node = new FieldSelectionMapParser("[[id]]").Parse();
        var visitor = new CollectingVisitor();

        // act
        visitor.Visit(node, null);

        // assert
        visitor.VisitLog.MatchInlineSnapshot(
            """
            Enter ListValueSelection
            Enter ListValueSelection
            Enter Path
            Enter PathSegment
            Enter Name
            Leave Name
            Leave PathSegment
            Leave Path
            Leave ListValueSelection
            Leave ListValueSelection
            """);
    }

    [Fact]
    public void VisitChildren_PathSegmentArguments_DescendsIntoArgumentValues()
    {
        // arrange
        var node = new FieldSelectionMapParser("width(unit: IMPERIAL)").Parse();
        var visitor = new CollectingVisitor();

        // act
        visitor.Visit(node, null);

        // assert
        Assert.Multiple(
            () => Assert.Contains(FieldSelectionMapSyntaxKind.Argument, visitor.EnteredKinds),
            () => Assert.Contains(FieldSelectionMapSyntaxKind.EnumValue, visitor.EnteredKinds));
    }

    [Fact]
    public void VisitChildren_ContextPathWithTypeName_VisitsContextNameBeforeTypeNameAndSegment()
    {
        // arrange
        var node = new FieldSelectionMapParser("$ctx<User>.locale").Parse();
        var visitor = new NameCollectingVisitor();

        // act
        visitor.Visit(node, null);

        // assert
        Assert.Equal(["ctx", "User", "locale"], visitor.Names);
    }

    [Fact]
    public void VisitChildren_ObjectFieldSelectionArguments_DescendsIntoArgumentValues()
    {
        // arrange
        var node = new FieldSelectionMapParser("{ width(unit: IMPERIAL) }").Parse();
        var visitor = new CollectingVisitor();

        // act
        visitor.Visit(node, null);

        // assert
        Assert.Multiple(
            () => Assert.Contains(FieldSelectionMapSyntaxKind.Argument, visitor.EnteredKinds),
            () => Assert.Contains(FieldSelectionMapSyntaxKind.EnumValue, visitor.EnteredKinds));
    }

    [Fact]
    public void VisitChildren_ArgumentValueWithEveryLeafKind_VisitsInDepthFirstOrder()
    {
        // arrange
        var node = new FieldSelectionMapParser(
            "f(a: { k: [1, 1.5, \"s\", true, null, SOME_ENUM] })").Parse();
        var visitor = new CollectingVisitor();

        // act
        visitor.Visit(node, null);

        // assert
        visitor.VisitLog.MatchInlineSnapshot(
            """
            Enter Path
            Enter PathSegment
            Enter Name
            Leave Name
            Enter Argument
            Enter Name
            Leave Name
            Enter ObjectValue
            Enter ObjectField
            Enter Name
            Leave Name
            Enter ListValue
            Enter IntValue
            Leave IntValue
            Enter FloatValue
            Leave FloatValue
            Enter StringValue
            Leave StringValue
            Enter BooleanValue
            Leave BooleanValue
            Enter NullValue
            Leave NullValue
            Enter EnumValue
            Leave EnumValue
            Leave ListValue
            Leave ObjectField
            Leave ObjectValue
            Leave Argument
            Leave PathSegment
            Leave Path
            """);
    }

    [Fact]
    public void VisitChildren_EnterReturnsBreakOnFirstListItem_StopsTraversal()
    {
        // arrange
        // breaking on the first int value stops before the remaining list items are entered.
        var node = new FieldSelectionMapParser("f(a: [1, 2, 3])").Parse();
        var visitor = new BreakingVisitor(FieldSelectionMapSyntaxKind.IntValue);

        // act
        visitor.Visit(node, null);

        // assert
        visitor.VisitLog.MatchInlineSnapshot(
            """
            Enter Path
            Enter PathSegment
            Enter Name
            Leave Name
            Enter Argument
            Enter Name
            Leave Name
            Enter ListValue
            Enter IntValue
            """);
    }

    [Fact]
    public void Visit_Should_VisitCoalesceBranchesInOrder_When_CoalesceIsObjectFieldValue()
    {
        // arrange
        var node = new FieldSelectionMapParser("{ a: b ?? c ?? $(1) }").Parse();
        var visitor = new CollectingVisitor();

        // act
        visitor.Visit(node, null);

        // assert
        visitor.VisitLog.MatchInlineSnapshot(
            """
            Enter ObjectValueSelection
            Enter ObjectFieldSelection
            Enter Name
            Leave Name
            Enter CoalesceValueSelection
            Enter Path
            Enter PathSegment
            Enter Name
            Leave Name
            Leave PathSegment
            Leave Path
            Enter Path
            Enter PathSegment
            Enter Name
            Leave Name
            Leave PathSegment
            Leave Path
            Enter LiteralValueSelection
            Enter IntValue
            Leave IntValue
            Leave LiteralValueSelection
            Leave CoalesceValueSelection
            Leave ObjectFieldSelection
            Leave ObjectValueSelection
            """);
    }

    private sealed class NameCollectingVisitor() : FieldSelectionMapSyntaxVisitor<object?>(Continue)
    {
        public List<string> Names { get; } = [];

        protected override ISyntaxVisitorAction Enter(NameNode node, object? context)
        {
            Names.Add(node.Value);

            return base.Enter(node, context);
        }
    }

    private sealed class CollectingVisitor() : FieldSelectionMapSyntaxVisitor<object?>(Continue)
    {
        private readonly List<string> _log = [];

        public List<FieldSelectionMapSyntaxKind> EnteredKinds { get; } = [];

        public string VisitLog => string.Join(Environment.NewLine, _log);

        protected override ISyntaxVisitorAction Enter(
            IFieldSelectionMapSyntaxNode node,
            object? context)
        {
            EnteredKinds.Add(node.Kind);
            _log.Add($"Enter {node.Kind}");

            return base.Enter(node, context);
        }

        protected override ISyntaxVisitorAction Leave(
            IFieldSelectionMapSyntaxNode node,
            object? context)
        {
            _log.Add($"Leave {node.Kind}");

            return base.Leave(node, context);
        }
    }

    private sealed class BreakingVisitor(FieldSelectionMapSyntaxKind breakOn)
        : FieldSelectionMapSyntaxVisitor<object?>(Continue)
    {
        private readonly List<string> _log = [];

        public string VisitLog => string.Join(Environment.NewLine, _log);

        protected override ISyntaxVisitorAction Enter(
            IFieldSelectionMapSyntaxNode node,
            object? context)
        {
            _log.Add($"Enter {node.Kind}");

            if (node.Kind == breakOn)
            {
                return Break;
            }

            return base.Enter(node, context);
        }

        protected override ISyntaxVisitorAction Leave(
            IFieldSelectionMapSyntaxNode node,
            object? context)
        {
            _log.Add($"Leave {node.Kind}");

            return base.Leave(node, context);
        }
    }

    [Fact]
    public void VisitChildren_FunctionCallChain_VisitsReceiverBeforeNameAndArguments()
    {
        // arrange
        var node = new FieldSelectionMapParser("addresses->first(1).city").Parse();
        var visitor = new CollectingVisitor();

        // act
        visitor.Visit(node, null);

        // assert
        visitor.VisitLog.MatchInlineSnapshot(
            """
            Enter FunctionCallPath
            Enter FunctionCall
            Enter Path
            Enter PathSegment
            Enter Name
            Leave Name
            Leave PathSegment
            Leave Path
            Enter Name
            Leave Name
            Enter IntValue
            Leave IntValue
            Leave FunctionCall
            Enter PathSegment
            Enter Name
            Leave Name
            Leave PathSegment
            Leave FunctionCallPath
            """);
    }

    [Fact]
    public void VisitChildren_FixedValueCallChain_VisitsLiteralBeforeNameAndArguments()
    {
        // arrange
        var node = new FieldSelectionMapParser("$(\"a\")->f(1)").Parse();
        var visitor = new CollectingVisitor();

        // act
        visitor.Visit(node, null);

        // assert
        visitor.VisitLog.MatchInlineSnapshot(
            """
            Enter FunctionCall
            Enter LiteralValueSelection
            Enter StringValue
            Leave StringValue
            Leave LiteralValueSelection
            Enter Name
            Leave Name
            Enter IntValue
            Leave IntValue
            Leave FunctionCall
            """);
    }

    [Fact]
    public void VisitChildren_Should_VisitParameterBeforeBody_When_ArgumentIsLambda()
    {
        // arrange
        var node = new FieldSelectionMapParser("a->f(x => x.b)").Parse();
        var visitor = new CollectingVisitor();

        // act
        visitor.Visit(node, null);

        // assert
        visitor.VisitLog.MatchInlineSnapshot(
            """
            Enter FunctionCall
            Enter Path
            Enter PathSegment
            Enter Name
            Leave Name
            Leave PathSegment
            Leave Path
            Enter Name
            Leave Name
            Enter Lambda
            Enter Name
            Leave Name
            Enter Path
            Enter PathSegment
            Enter Name
            Leave Name
            Enter PathSegment
            Enter Name
            Leave Name
            Leave PathSegment
            Leave PathSegment
            Leave Path
            Leave Lambda
            Leave FunctionCall
            """);
    }

    [Fact]
    public void VisitChildren_Should_VisitAllMembers_When_ArgumentsAreExpressionListAndObject()
    {
        // arrange
        var node = new FieldSelectionMapParser("a->f([$args.x], { k: $args.y })").Parse();
        var visitor = new CollectingVisitor();

        // act
        visitor.Visit(node, null);

        // assert
        Assert.Equal(
            [
                FieldSelectionMapSyntaxKind.FunctionArgumentList,
                FieldSelectionMapSyntaxKind.FunctionArgumentObject,
                FieldSelectionMapSyntaxKind.FunctionArgumentObjectField
            ],
            visitor.EnteredKinds.Where(kind => kind is
                FieldSelectionMapSyntaxKind.FunctionArgumentList
                or FieldSelectionMapSyntaxKind.FunctionArgumentObject
                or FieldSelectionMapSyntaxKind.FunctionArgumentObjectField));
    }
}
