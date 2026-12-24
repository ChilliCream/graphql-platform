using HotChocolate.Fusion.Logging;

namespace HotChocolate.Fusion.Connectors;

public sealed class ConnectorSelectionCompositionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Compose_Should_FailWithSyntaxError_When_ConnectorSelectionIsMalformed(bool withSibling)
    {
        // arrange
        const string selection = "{ id name";
        var sibling = withSibling ? "health: String @map(selection: \"status\")" : "";
        var schema = CreateSchema(selection, sibling);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.MappingInvalidSyntax, entry.Code);
        Assert.Equal("Query.userById", entry.Coordinate?.ToString());
        Assert.Equal(
            "'mapping text' is not allowed in 'selection' ('crm', 'Query.userById', 1:10): "
            + "Expected a 'Name'-token, but found a 'EndOfFile'-token.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_KeepConnectorField_When_SelectionIsComplete()
    {
        // arrange
        var schema = CreateSchema("{ id name }", "health: String @map(selection: \"status\")");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        Assert.Equal(
            ["health", "userById"],
            result.Value.QueryType!.Fields.AsEnumerable().Select(f => f.Name).Order());
    }

    [Fact]
    public void Compose_Should_ReportMissingField_When_SelectionIsIncomplete()
    {
        // arrange
        var schema = CreateSchema("{ id }", "health: String @map(selection: \"status\")");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorFieldNotProvided, entry.Code);
        Assert.Equal("User.name", entry.Coordinate?.ToString());
    }

    [Fact]
    public void Compose_Should_SkipConnector_When_ValidSelectionProvidesNoFields()
    {
        // arrange
        var schema = CreateSchema(
            "{}",
            "users: [User] @http(route: \"https://crm.example.com/users\", "
            + "selection: \"items[{ id name }]\")");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        Assert.Equal("users", Assert.Single(result.Value.QueryType!.Fields.AsEnumerable()).Name);
    }

    [Fact]
    public void Compose_Should_KeepConnectorField_When_SelectionIsObjectLiteral()
    {
        // arrange
        var schema = CreateSchema(
            "$({ id: 1, name: 'a' })",
            "health: String @map(selection: \"status\")");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        Assert.Equal(
            ["health", "userById"],
            result.Value.QueryType!.Fields.AsEnumerable().Select(f => f.Name).Order());
    }

    [Theory]
    [InlineData("{ id nope }")]
    [InlineData("$({ id: 1, nope: 2 })")]
    public void Compose_Should_ReportMissingField_When_SelectionNamesUnknownField(string selection)
    {
        // arrange
        var schema = CreateSchema(selection, "health: String @map(selection: \"status\")");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorFieldNotProvided, entry.Code);
        Assert.Equal("User.name", entry.Coordinate?.ToString());
    }

    [Fact]
    public void Compose_Should_Fail_When_ObjectLiteralProvidesFieldWithArguments()
    {
        // arrange
        var schema = new SourceSchemaText(
            "crm",
            """
            type Query {
                userById(id: ID!): User
                    @http(
                        route: "https://crm.example.com/users/{$args.id}"
                        selection: "$({ name: 'a' })")
            }

            type User {
                name(format: String): String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorSelectionProvidesFieldWithArguments, entry.Code);
        Assert.Equal("Query.userById", entry.Coordinate?.ToString());
    }

    private static SourceSchemaText CreateSchema(string selection, string sibling)
        => new(
            "crm",
            $$"""
            type Query {
                userById(id: ID!): User
                    @http(route: "https://crm.example.com/users/{$args.id}", selection: "{{selection}}")
                {{sibling}}
            }

            type User {
                id: ID!
                name: String
            }
            """);
}
