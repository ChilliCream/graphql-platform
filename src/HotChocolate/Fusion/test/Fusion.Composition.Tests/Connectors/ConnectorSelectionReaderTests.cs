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

    [Theory]
    [InlineData(
        """$({})->fusion__apollo_merge({ id: $(1) }, { address: $({})->fusion__apollo_merge({ city: $("N") }) }, { id: $(2) })""",
        "User.id,User.address,Address.city,User.id")]
    [InlineData(
        """[$({})->fusion__apollo_merge({ name: $("N") }, [$args.spread, $(["id"])])]""",
        "User.name,User.id")]
    [InlineData("""$({})->merge({ id: $(1) })""", "")]
    [InlineData("""$(true)->fusion__apollo_merge({ id: $(1) })""", "")]
    public void ReadProvidedFields_Should_VisitOnlyOrderedApolloObjectMerge(
        string source,
        string expected)
    {
        // arrange
        var schema = CreateSchema();

        // act
        var result = ConnectorSelectionReader.ReadProvidedFields(
            schema, source, schema.Types["User"]);

        // assert
        Assert.True(result.IsParsed);
        Assert.Equal(expected, string.Join(',', result.Fields.Select(f => f.Field.Coordinate)));
    }

    [Fact]
    public void ReadProvidedFields_Should_PreserveParents_When_OrderedMergeIsProjected()
    {
        // arrange
        var schema = CreateSchema();
        const string source = """
            { address: $args.value->fusion__apollo_project(x => $({})->fusion__apollo_merge({ city: $(1) })) }
            """;

        // act
        var result = ConnectorSelectionReader.ReadProvidedFields(
            schema, source, schema.Types["User"]);

        // assert
        Assert.True(result.IsParsed);
        Assert.Equal(["User.address", "Address.city"],
            result.Fields.Select(f => f.Field.Coordinate.ToString()));
        Assert.Equal(
            [null, "User.address"],
            result.Fields.Select(f => f.Parent?.Field.Coordinate.ToString()));
    }

    [Theory]
    [InlineData(
        """$(true)->fusion__apollo_root()->fusion__apollo_spread_guard($args.a).{ name: $(1), id: $(true)->fusion__apollo_spread_key(0, "id") }""",
        "User.name,User.id")]
    [InlineData(
        """{ address: $args.value->fusion__apollo_project(x => $args.v->fusion__apollo_group()[{ value: { city: $(1) } }]->fusion__apollo_ungroup()) }""",
        "User.address,Address.city")]
    [InlineData(
        """{ address: $(true)->fusion__apollo_merge($args.x->fusion__apollo_project(x => $args.v->fusion__apollo_group()[{ value: { city: $(1) } }]->fusion__apollo_ungroup()), $args.y->fusion__apollo_project(x1 => $args.v->fusion__apollo_group()[{ value: { city: $(2) } }]->fusion__apollo_ungroup())) }""",
        "User.address,Address.city,Address.city")]
    [InlineData(
        """$(true)->fusion__apollo_root()->fusion__apollo_prop("data")->fusion__apollo_as_object().{ id: $(1), name: $(2) }""",
        "User.id,User.name")]
    [InlineData(
        """$(true)->fusion__apollo_root()->fusion__apollo_prop("data")->fusion__apollo_project(x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1), name: $(2) } }]->fusion__apollo_ungroup())""",
        "User.id,User.name")]
    [InlineData(
        """$(true)->fusion__apollo_root()->fusion__apollo_prop("data")->fusion__apollo_as_list()[{ id: $(1), name: $(2) }]""",
        "User.id,User.name")]
    [InlineData(
        """$(true)->root()->spread_guard($args.a).{ name: $(1) }""",
        "User.name")]
    [InlineData(
        """{ address: $args.value->first().{ city: $(1) } }""",
        "User.address,Address.city")]
    public void ReadProvidedFields_Should_ListPerKeyFields_When_ApolloFunctionsWrapTheObject(
        string source,
        string expected)
    {
        // arrange
        var schema = CreateSchema();

        // act
        var result = ConnectorSelectionReader.ReadProvidedFields(
            schema, source, schema.Types["User"]);

        // assert
        Assert.True(result.IsParsed);
        Assert.Equal(expected, string.Join(',', result.Fields.Select(f => f.Field.Coordinate)));
    }

    [Fact]
    public void ReadProvidedFields_Should_KeepProvidedFields_When_SelectionReadsQuotedKeys()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var result = ConnectorSelectionReader.ReadProvidedFields(
            schema,
            "{ id: 'user-id' address: 'home-address'.{ city: 'city-name' } }",
            schema.Types["User"]);

        // assert
        Assert.True(result.IsParsed);
        Assert.Equal(
            ["User.id", "User.address", "Address.city"],
            result.Fields.Select(f => f.Field.Coordinate.ToString()).ToArray());
    }

    private static MutableSchemaDefinition CreateSchema()
        => SchemaParser.Parse(
            // lang=graphql
            """
            type Query {
                node: Node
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
