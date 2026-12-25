namespace HotChocolate.Fusion.Mapping;

public sealed class MappingSyntaxCompositionTests
{
    [Fact]
    public void Compose_Should_ReportRequireInvalidSyntax_When_OrdinaryMappingCannotBeParsed()
    {
        // arrange
        var schema = new SourceSchemaText("A", """
            type Query {
                field(arg: String @require(field: "non-existent")): String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(log);
        Assert.Equal("REQUIRE_INVALID_SYNTAX", error.Code);
        Assert.Equal(
            "The @require directive on argument 'Query.field(arg:)' in schema 'A' contains invalid syntax in the 'field' argument.",
            error.Message);
    }

    [Theory]
    [InlineData(
        "non-existent",
        "IS_INVALID_SYNTAX",
        "The @is directive on argument 'Query.personById(id:)' in schema 'A' contains invalid syntax in the 'field' argument.")]
    [InlineData(
        "$tenantContext.identifier",
        "IS_FIELDS_HAS_CONTEXT_PATH",
        "The @is directive on argument 'Query.personById(id:)' in schema 'A' contains a context path. A context path is only allowed in the 'field' argument of the @require directive.")]
    [InlineData(
        "identifier(scope: LOCAL)",
        "KEY_INVALID_ARGUMENTS",
        "A @key directive on type 'Person' in schema 'A' specifies invalid arguments. The argument 'scope' does not exist on field 'Person.identifier'.")]
    [InlineData(
        "identifier->first()",
        "MAPPING_CONSTRUCT_NOT_ALLOWED",
        "'first()' is not allowed in '@is' ('A', 'Query.personById(id:)', 1:13): a lookup map cannot call functions.")]
    public void Compose_Should_ReportExpectedDiagnostic_When_OrdinaryLookupMappingIsInvalid(
        string mapping,
        string code,
        string message)
    {
        // arrange
        var schema = new SourceSchemaText("A", $$"""
            type Query {
                personById(id: ID! @is(field: "{{mapping}}")): Person @lookup
            }

            type Person @context(name: "tenantContext") {
                identifier: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(log);
        Assert.Equal(code, error.Code);
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void Compose_Should_ReadLiteralAsText_When_ConnectorLiteralUsesSingleQuotes()
    {
        // arrange
        var schema = new SourceSchemaText("A", """
            type Query {
                value: String @http(
                    route: "https://example.com"
                    body: "$('->fusion__x()')"
                    selection: "value"
                )
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Theory]
    [InlineData(
        "require",
        "'mapping text' is not allowed in '@require' ('A', 'Query.product(id:)', 1:1): Unexpected character '?'.")]
    [InlineData(
        "is",
        "'mapping text' is not allowed in '@is' ('A', 'Query.product(id:)', 1:1): Unexpected character '?'.")]
    public void Compose_Should_ReportMappingInvalidSyntax_When_ConnectorMappingCannotBeParsed(
        string directive,
        string message)
    {
        // arrange
        var schema = new SourceSchemaText("A", $$"""
            type Query {
                product(id: ID! @{{directive}}(field: "?")): Product @lookup
                    @http(route: "https://example.com/products/{$args.id}", selection: "id")
            }

            type Product {
                id: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(log);
        Assert.Equal("MAPPING_INVALID_SYNTAX", error.Code);
        Assert.Equal(message, error.Message);
        Assert.Equal("Query.product(id:)", error.Coordinate.ToString());
    }

    [Theory]
    [InlineData(
        "$",
        "id",
        "Query.product",
        "'mapping text' is not allowed in 'selection' ('A', 'Query.product', 1:2): "
        + "Expected a 'Name'-token, but found a 'EndOfFile'-token.")]
    [InlineData(
        "id",
        "$.a",
        "Product.title",
        "'mapping text' is not allowed in 'selection' ('A', 'Product.title', 1:2): "
        + "Expected a 'Name'-token, but found a 'Period'-token.")]
    public void Compose_Should_ReportMappingInvalidSyntax_When_SelectionUsesApolloSpelling(
        string httpSelection,
        string mapSelection,
        string coordinate,
        string message)
    {
        // arrange
        var schema = new SourceSchemaText("A", $$"""
            type Query {
                product: Product
                    @http(route: "https://example.com/products", selection: "{{httpSelection}}")
            }

            type Product {
                id: ID!
                title: String @map(selection: "{{mapSelection}}")
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(log);
        Assert.Equal("MAPPING_INVALID_SYNTAX", error.Code);
        Assert.Equal(message, error.Message);
        Assert.Equal(coordinate, error.Coordinate.ToString());
    }
}
