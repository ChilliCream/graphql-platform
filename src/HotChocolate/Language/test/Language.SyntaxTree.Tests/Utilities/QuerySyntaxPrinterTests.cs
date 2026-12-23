namespace HotChocolate.Language.SyntaxTree.Utilities;

public sealed class QuerySyntaxPrinterTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{ a deep {} ... on Type {} }")]
    [InlineData("fragment Frag on Type {}")]
    public void Serialize_EmptySelectionSetNoIndentation_InOutShouldBeTheSame(string query)
    {
        // arrange
        var queryDocument = Utf8GraphQLParser.Parse(query);

        // act
        var result = queryDocument.ToString(false);

        // assert
        Assert.Equal(query, result);
    }

    [Fact]
    public void Serialize_ShortHandQueryNoIndentation_InOutShouldBeTheSame()
    {
        // arrange
        const string query =
            """
            { foo(s: "String") { bar @foo { baz @foo @bar } } }
            """;
        var queryDocument = Utf8GraphQLParser.Parse(query);

        // act
        var result = queryDocument.ToString(false);

        // assert
        Assert.Equal(query, result);
    }

    [Fact]
    public void Serialize_ShortHandQueryWithIndentation_OutputIsFormatted()
    {
        // arrange
        const string query =
            """
            { foo(s: "String") { bar @foo { baz @foo @bar } } }
            """;
        var queryDocument = Utf8GraphQLParser.Parse(query);

        // act
        var result = queryDocument.ToString(false);

        // assert
        Assert.Equal(query, result);
    }

    [Fact]
    public void Serialize_ShortHandQueryWithIndentation_LineBetweenFields()
    {
        // arrange
        const string query = "{ foo { foo bar { foo @foo @bar bar @bar baz } } }";
        var queryDocument = Utf8GraphQLParser.Parse(query);

        // act
        var result = queryDocument.ToString();

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public void Serialize_KitchenSinkWithIndentation_OutputIsFormatted()
    {
        // arrange
        var query = FileResource.Open("kitchen-sink.graphql");
        var queryDocument = Utf8GraphQLParser.Parse(query);

        // act
        var result = queryDocument.ToString();

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public void Serialize_KitchenSinkWithoutIndentation_OutputIsOneLine()
    {
        // arrange
        var query = FileResource.Open("kitchen-sink.graphql");
        var queryDocument = Utf8GraphQLParser.Parse(query);

        // act
        var result = queryDocument.ToString();

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public void Serialize_KitchenSinkWithIndentation_CanBeParsed()
    {
        // arrange
        var query = FileResource.Open("kitchen-sink.graphql");
        var queryDocument = Utf8GraphQLParser.Parse(query);

        // act
        var result = queryDocument.ToString();

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public void Serialize_KitchenSinkWithoutIndentation_CanBeParsed()
    {
        // arrange
        var query = FileResource.Open("kitchen-sink.graphql");
        var queryDocument = Utf8GraphQLParser.Parse(query);

        // act
        var serializedQuery = queryDocument.ToString();

        // assert
        var parsedQuery = Utf8GraphQLParser.Parse(serializedQuery);
        Assert.Equal(serializedQuery, parsedQuery.ToString());
    }

    [Fact]
    public void Serialize_QueryWithVarDeclaration_InOutShouldBeTheSame()
    {
        // arrange
        const string query =
            """
            query Foo($bar: [String!]!) { foo(s: "String") { bar @foo { baz @foo @bar } } }
            """;
        var queryDocument = Utf8GraphQLParser.Parse(query);

        // act
        var serializedQuery = queryDocument.ToString(false);

        // assert
        Assert.Equal(query, serializedQuery);
    }

    [Fact]
    public void Serialize_FragmentWithVariableDefs_InOutShouldBeTheSame()
    {
        // arrange
        const string query = "fragment Foo ($bar: [String!]!) on Bar { baz }";
        var queryDocument = Utf8GraphQLParser.Parse(query,
            new ParserOptions(allowFragmentVariables: true));

        // act
        var result = queryDocument.ToString(false);

        // assert
        Assert.Equal(query, result);
    }

    // https://github.com/ChilliCream/graphql-platform/issues/1997
    [Fact]
    public void Serialize_QueryWithDirectivesOnVariables_InOutShouldBeTheSame()
    {
        // arrange
        const string query =
            """
            query Foo($variable: String @foo) { foo(a: $variable) }
            """;
        var queryDocument = Utf8GraphQLParser.Parse(query);

        // act
        var result = queryDocument.ToString(false);

        // assert
        Assert.Equal(query, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToString_Should_PrintBlockStringsThatParseToTheSameValue_When_ValuesHaveUpToSixCharacters(
        bool indented)
    {
        // arrange
        var values = CreateStrings(" \t\n\ra\"\\", maxLength: 6);

        // act
        var failingValues = values.Where(value => !RoundTrips(value, indented)).ToList();

        // assert
        Assert.Empty(failingValues);
    }

    [Theory]
    [InlineData("\"d\" query { a }", false)]
    [InlineData("\"d\" query { a }", true)]
    [InlineData("\"\"\"\nThe first line.\nThe second line.\n\"\"\" query { a }", false)]
    [InlineData("\"\"\"\nThe first line.\nThe second line.\n\"\"\" query { a }", true)]
    [InlineData("\"d\" query Q { a }", false)]
    [InlineData("\"d\" query Q { a }", true)]
    public void ToString_Should_PrintDescriptionThatParsesBack_When_AnonymousQueryHasDescription(
        string query,
        bool indented)
    {
        // arrange
        // WithName(null) turns the named query into an anonymous one
        var node = ((OperationDefinitionNode)Utf8GraphQLParser.Parse(query).Definitions[0]).WithName(null);

        // act
        var printed = node.ToString(indented);
        var reparsed = (OperationDefinitionNode)Utf8GraphQLParser.Parse(printed).Definitions[0];

        // assert
        Assert.Equal(node.Description!.Value, reparsed.Description?.Value);
        Assert.Equal(printed, reparsed.ToString(indented));
    }

    private static bool RoundTrips(string value, bool indented)
    {
        var blockString = new StringValueNode(null, value, block: true);
        var variable = new VariableDefinitionNode(
            null,
            new VariableNode("id"),
            blockString,
            new NamedTypeNode("ID"),
            null,
            []);
        var field = new FieldNode("f").WithArguments([new ArgumentNode("x", blockString)]);
        var document = new DocumentNode(
        [
            new OperationDefinitionNode(
                null,
                new NameNode("Q"),
                blockString,
                OperationType.Query,
                [variable],
                [],
                new SelectionSetNode([field]))
        ]);

        var printed = document.ToString(indented);
        DocumentNode reparsed;

        try
        {
            reparsed = Utf8GraphQLParser.Parse(printed);
        }
        catch (SyntaxException)
        {
            return false;
        }

        var operation = (OperationDefinitionNode)reparsed.Definitions[0];
        var argument = ((FieldNode)operation.SelectionSet.Selections[0]).Arguments[0];

        return operation.Description?.Value == value
            && operation.VariableDefinitions[0].Description?.Value == value
            && ((StringValueNode)argument.Value).Value == value
            && reparsed.ToString(indented) == printed;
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
}
