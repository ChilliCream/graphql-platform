using static HotChocolate.Fusion.CompositionTestHelper;

namespace HotChocolate.Fusion;

public sealed class ListSelectionCompositionTests
{
    [Fact]
    public void Compose_Should_ReportInvalidFields_When_RequireSelectsNonListField()
    {
        // arrange
        const string schema = """
            type Query { user: User }
            type User {
                items: Item
                value(arg: [ItemInput] @require(field: "items[{ id }]")): String
            }
            type Item { id: ID }
            input ItemInput { id: ID }
            """;

        // act
        var (_, log) = ComposeSourceSchemas([new("A", schema)]);

        // assert
        var entry = Assert.Single(log);
        Assert.Equal("REQUIRE_INVALID_FIELDS", entry.Code);
        Assert.Equal(
            "The @require directive on argument 'User.value(arg:)' in schema 'A' specifies an invalid field "
                + "selection against the composed schema.",
            entry.Message);
        Assert.Equal(
            [
                "The field 'items' must have a list type but has type 'Item'.",
                "The required path 'User.items.id' selects only fields that the requiring source schema 'A' "
                    + "serves."
            ],
            (IEnumerable<string>)entry.Extensions["errors"]!);
    }

    [Fact]
    public void Compose_Should_ReportInvalidFields_When_RequireArgumentIsNotList()
    {
        // arrange
        const string schema = """
            type Query { user: User }
            type User {
                items: [Item]
                value(arg: ItemInput @require(field: "items[{ id }]")): String
            }
            type Item { id: ID }
            input ItemInput { id: ID }
            """;

        // act
        var (_, log) = ComposeSourceSchemas([new("A", schema)]);

        // assert
        var entry = Assert.Single(log);
        Assert.Equal("REQUIRE_INVALID_FIELDS", entry.Code);
        Assert.Equal(
            "The @require directive on argument 'User.value(arg:)' in schema 'A' specifies an invalid field "
                + "selection against the composed schema.",
            entry.Message);
        Assert.Equal(
            [
                "Expected a list input type but found 'ItemInput'.",
                "The required path 'User.items.id' selects only fields that the requiring source schema 'A' "
                    + "serves."
            ],
            (IEnumerable<string>)entry.Extensions["errors"]!);
    }

    [Fact]
    public void Compose_Should_ReportInvalidFields_When_IsSelectsNonListField()
    {
        // arrange
        const string schema = """
            type Query { userByItems(items: [ItemInput] @is(field: "items[{ id }]")): User @lookup }
            type User { items: Item }
            type Item { id: ID }
            input ItemInput { id: ID }
            """;

        // act
        var (_, log) = ComposeSourceSchemas([new("A", schema)]);

        // assert
        var entry = Assert.Single(log);
        Assert.Equal("IS_INVALID_FIELDS", entry.Code);
        Assert.Equal(
            "The @is directive on argument 'Query.userByItems(items:)' in schema 'A' specifies an invalid field "
                + "selection against the composed schema.",
            entry.Message);
        Assert.Equal(
            ["The field 'items' must have a list type but has type 'Item'."],
            (IEnumerable<string>)entry.Extensions["errors"]!);
    }
}
