using static HotChocolate.Fusion.CompositionTestHelper;

namespace HotChocolate.Fusion;

public sealed class RootListCompositionTests
{
    [Theory]
    [InlineData("ID", "[id]")]
    [InlineData("[ID]", "[id]")]
    [InlineData("ID", "[{ id }]")]
    public void Compose_Should_ReportPlaceDiagnostic_When_RequireUsesRootList(string argumentType, string mapping)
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
        Assert.Equal("MAPPING_CONSTRUCT_NOT_ALLOWED", entry.Code);
        Assert.Equal(
            "'root list' is not allowed in '@require' ('A', 'User.value(arg:)', 1:1): "
            + "root lists are only allowed in connector request and response mappings.",
            entry.Message);
        Assert.Equal(
            [("column", (object?)1), ("line", (object?)1)],
            entry.Extensions
                .OrderBy(extension => extension.Key, StringComparer.Ordinal)
                .Select(extension => (extension.Key, extension.Value)));
    }

    [Fact]
    public void Compose_Should_ReportPlaceDiagnostic_When_IsUsesRootList()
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
        Assert.Equal("MAPPING_CONSTRUCT_NOT_ALLOWED", entry.Code);
        Assert.Equal(
            "'root list' is not allowed in '@is' ('A', 'Query.userById(id:)', 1:1): "
            + "root lists are only allowed in connector request and response mappings.",
            entry.Message);
        Assert.Equal(
            [("column", (object?)1), ("line", (object?)1)],
            entry.Extensions
                .OrderBy(extension => extension.Key, StringComparer.Ordinal)
                .Select(extension => (extension.Key, extension.Value)));
    }

    [Theory]
    [InlineData("[Item]", "[ItemInput]", "items[{ id }]")]
    [InlineData("[[Item]]", "[[ItemInput]]", "items[[{ id }]]")]
    public void Compose_Should_Succeed_When_RequireUsesPathList(string outputType, string inputType, string mapping)
    {
        // arrange
        var schemaA = $$"""
            type Query { user: User userById(id: ID!): User @lookup @internal }
            type User @key(fields: "id") { id: ID! items: {{outputType}} }
            type Item { id: ID }
            """;
        var schemaB = $$"""
            type Query { userById(id: ID!): User @lookup @internal }
            type User @key(fields: "id") {
                id: ID!
                value(arg: {{inputType}} @require(field: "{{mapping}}")): String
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
