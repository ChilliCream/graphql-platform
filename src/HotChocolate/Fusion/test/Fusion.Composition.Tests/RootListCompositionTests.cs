using static HotChocolate.Fusion.CompositionTestHelper;

namespace HotChocolate.Fusion;

public sealed class RootListCompositionTests
{
    [Theory]
    [InlineData("ID", "Expected a list input type but found 'ID'.")]
    [InlineData("[ID]", "Expected a list output type but found 'User'.")]
    public void Compose_Should_ReportInvalidFields_When_RequireUsesRootList(string argumentType, string error)
    {
        // arrange
        var schema = $$"""
            type Query { user: User }
            type User {
                id: ID
                value(arg: {{argumentType}} @require(field: "[id]")): String
            }
            """;

        // act
        var (result, log) = ComposeSourceSchemas([new("A", schema)]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal("REQUIRE_INVALID_FIELDS", entry.Code);
        Assert.Equal(
            "The @require directive on argument 'User.value(arg:)' in schema 'A' specifies an invalid field "
                + "selection against the composed schema.",
            entry.Message);
        Assert.Equal(
            [error, "The required field 'User.id' must not be served by the requiring source schema 'A'."],
            (IEnumerable<string>)entry.Extensions["errors"]!);
    }

    [Fact]
    public void Compose_Should_ReportInvalidFields_When_IsUsesRootList()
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
        Assert.Equal("IS_INVALID_FIELDS", entry.Code);
        Assert.Equal(
            "The @is directive on argument 'Query.userById(id:)' in schema 'A' specifies an invalid field "
                + "selection against the composed schema.",
            entry.Message);
        Assert.Equal(
            ["Expected a list input type but found 'ID'."],
            (IEnumerable<string>)entry.Extensions["errors"]!);
    }
}
