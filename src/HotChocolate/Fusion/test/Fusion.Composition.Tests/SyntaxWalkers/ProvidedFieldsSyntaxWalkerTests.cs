using HotChocolate.Fusion.Connectors;
using HotChocolate.Fusion.Language;
using HotChocolate.Types.Mutable;
using HotChocolate.Types.Mutable.Serialization;

namespace HotChocolate.Fusion.SyntaxWalkers;

public sealed class ProvidedFieldsSyntaxWalkerTests
{
    private static readonly MutableSchemaDefinition s_schema = SchemaParser.Parse(
        """
        type Query {
            user: User
            node: Node
            media: Media
        }

        type User {
            id: ID!
            name: String
            profile: Profile
            friends: [User]
        }

        type Profile {
            name: String
        }

        interface Node {
            id: ID!
        }

        type Product implements Node {
            id: ID!
        }

        union Media = Book | Movie

        type Book {
            title: String
        }

        type Movie {
            title: String
        }
        """);

    [Theory]
    [InlineData(
        "$({ id: 1, name: 'a' })",
        new[] { "User.id", "User.name" })]
    [InlineData(
        "$({ profile: { name: 'a' } })",
        new[] { "User.profile", "User.profile/Profile.name" })]
    [InlineData(
        "{ profile: $({ name: 'a' }) }",
        new[] { "User.profile", "User.profile/Profile.name" })]
    [InlineData(
        "$([{ id: 1 }, { name: 'a' }])",
        new[] { "User.id", "User.name" })]
    [InlineData(
        "$({ friends: [[{ id: 1 }]] })",
        new[] { "User.friends", "User.friends/User.id" })]
    [InlineData(
        "user ?? $({ id: 1 })",
        new[] { "User.id" })]
    [InlineData(
        "$({ id: 1 }) | $({ name: 'a' })",
        new[] { "User.id", "User.name" })]
    [InlineData(
        "$args.kind->match(['a', { id: 1 }], ['b', $({ name: 'b' })])",
        new[] { "User.id", "User.name" })]
    [InlineData(
        "$args.kind->match(['a', [$({ id: 1 })]], ['b', $([{ name: 'b' }])])",
        new[] { "User.id", "User.name" })]
    [InlineData(
        "$args.kind->match(['a', { profile: { name: 'a' } }])",
        new[] { "User.profile", "User.profile/Profile.name" })]
    [InlineData(
        "$args.kind->match(['a', { friends: [$({ id: 1 })] }])",
        new[] { "User.friends", "User.friends/User.id" })]
    [InlineData(
        "$args.kind->match(['a', { profile: $args.profile.{ name } }])",
        new[] { "User.profile", "User.profile/Profile.name" })]
    [InlineData(
        "$args.kind->match(['a', $args.user ?? $({ id: 1 }) | $({ name: 'a' })])",
        new[] { "User.id", "User.name" })]
    [InlineData(
        "$args.kind->match(['a', $args.other->match(['b', { id: 1 }])])",
        new[] { "User.id" })]
    [InlineData(
        "{ profile: $args.kind->match(['a', { name: 'a' }]) }",
        new[] { "User.profile", "User.profile/Profile.name" })]
    [InlineData(
        "$args.kind->match(['a', { id: 1 }, $args.kind], ['b', { name: 'b' }])",
        new[] { "User.name" })]
    [InlineData(
        "$args.kind->match(['a', { id: 1 }, 'b'], ['c', { name: 'c' }])",
        new[] { "User.name" })]
    [InlineData(
        "$({ nope: 1, id: { nope: 1 } })",
        new[] { "User.id" })]
    public void Collect_Should_ProvideKeys_When_SelectionHasObjectLiteral(
        string selection,
        string[] expected)
    {
        // arrange
        var map = new FieldSelectionMapParser(selection).Parse();

        // act
        var fields = ProvidedFieldsSyntaxWalker.Instance.Collect(
            s_schema, map, s_schema.Types["User"]);

        // assert
        Assert.Equal(expected, fields.Select(Format));
    }

    [Theory]
    [InlineData("Node", new[] { "Node.id", "Product.id" })]
    [InlineData("Media", new[] { "Book.title", "Movie.title" })]
    public void Collect_Should_ProvideKeysOfPossibleTypes_When_LiteralIsOfAbstractType(
        string typeName,
        string[] expected)
    {
        // arrange
        var map = new FieldSelectionMapParser("$({ id: 1, title: 'a' })").Parse();

        // act
        var fields = ProvidedFieldsSyntaxWalker.Instance.Collect(
            s_schema, map, s_schema.Types[typeName]);

        // assert
        Assert.Equal(expected, fields.Select(Format));
    }

    [Theory]
    [InlineData("$({})")]
    [InlineData("$([])")]
    [InlineData("$('a')")]
    [InlineData("$args.kind->match(['a', 1], ['b', $('b')])")]
    [InlineData("$args.kind->match(['a', $args.user.{ id }])")]
    [InlineData("$args.kind->match(['a', [$args.user.{ id }]])")]
    [InlineData("$args.kind->match(['a', { id: 1 }, $args.kind])")]
    [InlineData("$args.kind->match(['a', { id: 1 }, 'b'])")]
    public void Collect_Should_ProvideNothing_When_NoObjectLiteralCanBeTheResult(string selection)
    {
        // arrange
        var map = new FieldSelectionMapParser(selection).Parse();

        // act
        var fields = ProvidedFieldsSyntaxWalker.Instance.Collect(
            s_schema, map, s_schema.Types["User"]);

        // assert
        Assert.Empty(fields);
    }

    private static string Format(ConnectorProvidedField provided)
    {
        var field = $"{provided.DeclaringType.Name}.{provided.Field.Name}";

        return provided.Parent is null ? field : $"{Format(provided.Parent)}/{field}";
    }
}
