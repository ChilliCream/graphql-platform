using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using HotChocolate.Types.Mutable.Serialization;

namespace HotChocolate.Fusion.Connectors;

public sealed class ConnectorSelectionReaderTests
{
    [Fact]
    public void ReadProvidedFields_Should_ReturnParserError_When_SelectionCannotBeParsed()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var result = ConnectorSelectionReader.ReadProvidedFields(
            schema,
            "{ id name",
            schema.Types["User"]);

        // assert
        Assert.False(result.IsParsed);
        Assert.Empty(result.Fields);
        Assert.Equal("Expected a `Name`-token, but found a `EndOfFile`-token.", result.Error.Message);
        Assert.Equal(9, result.Error.Position);
    }

    [Fact]
    public void ReadProvidedFields_Should_ListFieldsWithTheirParents_When_SelectionIsNested()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var result = ConnectorSelectionReader.ReadProvidedFields(
            schema,
            "items[{ id address: { city } }]",
            schema.Types["User"]);

        // assert
        Assert.True(result.IsParsed);
        Assert.Equal(
            ["User.id", "User.address", "Address.city"],
            result.Fields.Select(f => f.Field.Coordinate.ToString()).ToArray());
        Assert.Equal(
            [null, null, "User.address"],
            result.Fields.Select(f => f.Parent?.Field.Coordinate.ToString()).ToArray());
    }

    [Fact]
    public void ReadProvidedFields_Should_IncludePossibleTypes_When_TypeIsAbstract()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var result = ConnectorSelectionReader.ReadProvidedFields(
            schema,
            "{ id }",
            schema.Types["Node"]);

        // assert
        Assert.Equal(
            ["Node.id", "User.id"],
            result.Fields.Select(f => f.Field.Coordinate.ToString()).ToArray());
        Assert.Equal(
            ["Node", "Node"],
            result.Fields.Select(f => f.Type.Name).ToArray());
    }

    [Fact]
    public void Reader_Should_ProvideElementFields_When_SelectionIsRootList()
    {
        // arrange
        var schema = CreateSchema();
        var type = schema.QueryType!.Fields["users"].Type;

        // act
        var result = ConnectorSelectionReader.ReadProvidedFields(schema, "[{ id name }]", type.AsTypeDefinition());

        // assert
        Assert.True(result.IsParsed);
        Assert.Equal(
            ["User.id", "User.name"],
            result.Fields.Select(f => f.Field.Coordinate.ToString()).ToArray());
    }

    private static MutableSchemaDefinition CreateSchema()
        => SchemaParser.Parse(
            // lang=graphql
            """
            type Query {
                node: Node
                users: [User!]!
            }

            interface Node {
                id: ID!
            }

            type User implements Node {
                id: ID!
                name: String
                address: Address
            }

            type Address {
                city: String
            }
            """);
}
