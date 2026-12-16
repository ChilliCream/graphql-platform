using static HotChocolate.Fusion.CompositionTestHelper;

namespace HotChocolate.Fusion;

public sealed class RootListCompositionTests
{
    [Theory]
    [InlineData("ID", "[id]")]
    [InlineData("[ID]", "[id]")]
    [InlineData("ID", "[{ id }]")]
    public void Compose_Should_ReportInvalidSyntax_When_RequireUsesRootList(string argumentType, string mapping)
    {
        // arrange
        var schema = $$"""
            type Query { user: User }
            type User {
                id: ID
                value(arg: {{argumentType}} @require(field: "{{mapping}}")): String
            }
            """;

        // act
        var (result, log) = ComposeSourceSchemas([new("A", schema)]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal("REQUIRE_INVALID_SYNTAX", entry.Code);
        Assert.Equal(
            "The @require directive on argument 'User.value(arg:)' in schema 'A' contains invalid syntax "
                + "in the 'field' argument.",
            entry.Message);
        Assert.Empty(entry.Extensions);
    }

    [Fact]
    public void Compose_Should_ReportInvalidSyntax_When_IsUsesRootList()
    {
        // arrange
        const string schema = """
            type Query { userById(id: ID @is(field: "[{ id }]")): User @lookup }
            type User { id: ID }
            """;

        // act
        var (result, log) = ComposeSourceSchemas([new("A", schema)]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal("IS_INVALID_SYNTAX", entry.Code);
        Assert.Equal(
            "The @is directive on argument 'Query.userById(id:)' in schema 'A' contains invalid syntax "
                + "in the 'field' argument.",
            entry.Message);
        Assert.Empty(entry.Extensions);
    }

    [Fact]
    public void Compose_Should_Succeed_When_RequireUsesPathList()
    {
        // arrange
        const string schemaA = """
            type Query { user: User userById(id: ID!): User @lookup @internal }
            type User @key(fields: "id") { id: ID! items: [Item] }
            type Item { id: ID }
            """;
        const string schemaB = """
            type Query { userById(id: ID!): User @lookup @internal }
            type User @key(fields: "id") {
                id: ID!
                value(arg: [ItemInput] @require(field: "items[{ id }]")): String
            }
            input ItemInput { id: ID }
            """;

        // act
        var (result, log) = ComposeSourceSchemas([new("A", schemaA), new("B", schemaB)]);

        // assert
        Assert.True(result.IsSuccess, string.Join("\n", log));
        Assert.Empty(log);
    }
}
